using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using LaminaPdf;
using Scrinium.Search.Extraction;

namespace Anaquel.Mac;

/// <summary>A page read on its own: its lines in pixels of the page as displayed, once turned <see cref="MacOcrPage.Rotation"/> quarter turns.</summary>
internal sealed class MacPageReading
{
    public int Page { get; set; }
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
    public int Rotation { get; set; }
    public List<MacOcrLine> Lines { get; set; } = new();

    /// <summary>Read in LaminaPDF's drawing: CoreGraphics left its letters out.</summary>
    public bool Redrawn { get; set; }
    public string Text => string.Join(Environment.NewLine, Lines.Select(line => line.Text));
    public int Words => Lines.Sum(line => line.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
}

/// <summary>How to read a page when it is not as the settings say.</summary>
internal sealed class MacReadOptions
{
    /// <summary>Two-letter keys.</summary>
    public IReadOnlyList<string> Languages { get; init; } = Array.Empty<string>();

    /// <summary>As <see cref="MacOcrPage.Rotation"/>; null = found out.</summary>
    public int? Turns { get; init; }

    /// <summary>For a picture: turned as its EXIF says and reduced, as <see cref="MacVisionOcrProvider.LoadScan"/> gives it. 0 = as it is stored.</summary>
    public int MaxSide { get; init; }

    /// <summary>For a page of a PDF: how many it has side by side, each one to be drawn as wide as when it is alone.</summary>
    public int Across { get; init; } = 1;
}

internal sealed class MacPageDifference
{
    public int Page { get; set; }
    public double Different { get; set; }
}

/// <summary>«Texto de los PDF» on the Mac: Vision reads single pages again, and puts our text in a copy of the PDF (as OcrService.Pages.cs and OcrService.Layer.cs on Windows).</summary>
internal sealed partial class MacVisionOcrProvider
{
    private static readonly JsonSerializerOptions LineJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Fewer words than this in a page is hardly a text: LaminaPDF draws it too, in case CoreGraphics left it out.</summary>
    private const int FewWords = 10;

    /// <summary>The text the index has for that version of the file is the OCR kept here: the file has none of its own. It opens no document.</summary>
    public bool IsIndexedText(string path, long size, long ticks, string hash, long textLength)
    {
        if (string.IsNullOrEmpty(hash)) return false;
        try
        {
            var file = CachePath(path, size, ticks, hash.ToUpperInvariant());
            return File.Exists(file) && File.ReadAllText(file, Encoding.UTF8).Trim().Length == textLength;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Reads some pages again and puts our text beside the one the PDF has, without changing anything.</summary>
    public async Task<List<PdfPageTexts>> ComparePagesAsync(string path, int wanted, IProgress<string>? progress, CancellationToken ct)
    {
        var name = Path.GetFileName(path);
        EnsureReadableSources(new[] { path });
        var about = Scrinium.Search.PdfPages.Inspect(path);
        if (about.NeedsPassword) throw new InvalidOperationException("está protegido con contraseña");
        var result = PdfTextComparison.PickPages(about.PageCount, wanted).Select(page => new PdfPageTexts { Page = page }).ToList();
        if (result.Count == 0) return result;
        PdfPageText.Read(path, result.Select(page => page.Page).ToList(), (i, text, scanned) => { result[i].Current = text; result[i].Scanned = scanned; }, ct);

        var pictures = Path.Combine(_dataDirectory, "Temp", "PdfTexts", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pictures);
        try
        {
            progress?.Report($"Leyendo la página {result[0].Page} de «{name}»…");
            var done = 0;
            await ReadPagesAsync(path, result.Select(page => page.Page).ToList(), pictures, read =>
            {
                var page = result.First(p => p.Page == read.Page);
                page.Ours = read.Text;
                page.Picture = File.ReadAllBytes(Path.Combine(pictures, read.Page + ".jpg"));
                if (++done < result.Count) progress?.Report($"Leyendo la página {result[done].Page} de «{name}»…");
            }, ct).ConfigureAwait(false);
            return result;
        }
        finally { DeleteFolder(pictures); }
    }

    /// <summary>
    /// Writes a copy of a scanned PDF where the text of the pages that our OCR reads better is ours. The other pages, the pictures, the bookmarks and the notes
    /// stay. The copy is checked against the original; if anything is off, it is deleted and this throws.
    /// </summary>
    public async Task<NewTextLayer> MakeNewTextLayerAsync(string source, string target, IProgress<string>? progress, CancellationToken ct)
    {
        EnsureReadableSources(new[] { source });
        PdfNewLayer.EnsureCanChange(source);
        var hash = FileHash.Of(source);
        var done = false;
        try
        {
            var name = Path.GetFileName(source);
            progress?.Report($"«{name}»: leyendo el texto que tiene…");
            var pages = Enumerable.Range(1, Scrinium.Search.PdfPages.Inspect(source).PageCount).Select(page => new PdfPageTexts { Page = page }).ToList();
            PdfPageText.Read(source, pages.Select(page => page.Page).ToList(), (i, text, scanned) => { pages[i].Current = text; pages[i].Scanned = scanned; }, ct);

            progress?.Report($"«{name}»: página 1 de {pages.Count}");
            var readings = new Dictionary<int, MacPageReading>();
            await ReadPagesAsync(source, pages.Select(page => page.Page).ToList(), null, read =>
            {
                readings[read.Page] = read;
                pages[read.Page - 1].Ours = read.Text;
                if (read.Page < pages.Count) progress?.Report($"«{name}»: página {read.Page + 1} de {pages.Count}");
            }, ct).ConfigureAwait(false);

            progress?.Report($"«{name}»: escribiendo el PDF nuevo…");
            var (changed, extras) = MacSearchablePdfWriter.WriteNewLayer(source, target, pages, readings, ct);

            progress?.Report($"«{name}»: comprobando el PDF nuevo…");
            PdfNewLayer.CheckContents(target, pages, changed, extras, ct);
            await RunLinesAsync(new[] { "--compare-pdfs", source, target, "--pages=" + List(changed.Order()) }, line =>
            {
                var page = JsonSerializer.Deserialize<MacPageDifference>(line, LineJson)!;
                if (page.Different <= PdfNewLayer.SameLook) return;
                OcrLog.Info($"Capa de texto: página {page.Page} de {source}, distinta en un {page.Different * 100:0.000} %");
                throw new InvalidOperationException("la página " + page.Page + " no se veía igual");
            }, ct).ConfigureAwait(false);

            var result = NewTextLayer.Of(pages, changed);
            result.SourceHash = hash;
            done = true;
            return result;
        }
        finally { if (!done && File.Exists(target)) File.Delete(target); }
    }

    /// <param name="pages">One-based.</param>
    /// <param name="pictures">Folder for a JPEG of each page as it was read («3.jpg»), or null.</param>
    internal async Task ReadPagesAsync(string path, IReadOnlyList<int> pages, string? pictures, Action<MacPageReading> read, CancellationToken ct, MacReadOptions? how = null)
    {
        // One at a time: two processes reading at once wait for each other in the neural engine, take thirty times longer and fail
        await _ocrGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var other = new OtherDrawing(this, path, pictures, how);
            var arguments = ReadArguments(path, pictures, how);
            arguments.Add("--pages=" + List(pages));
            // LaminaPDF's turn comes when the helper has finished, for the same reason
            var poor = new List<MacPageReading>();
            await RunLinesAsync(arguments, line =>
            {
                var page = JsonSerializer.Deserialize<MacPageReading>(line, LineJson) ?? throw new InvalidDataException("Vision devolvió un resultado vacío.");
                if (page.Words >= FewWords) read(page);
                else poor.Add(page);
            }, ct).ConfigureAwait(false);
            foreach (var page in poor) read(await other.ReadAsync(page, ct).ConfigureAwait(false));
        }
        finally { _ocrGate.Release(); }
    }

    private List<string> ReadArguments(string path, string? pictures, MacReadOptions? how)
    {
        var languages = how is null ? LanguageCodes() : how.Languages.Select(MacOcrLanguages.VisionCode).OfType<string>().ToList();
        if (languages.Count == 0) throw new InvalidOperationException("Selecciona al menos un idioma en la configuración de OCR.");
        var arguments = new List<string> { "--read-pages", path, "--languages=" + string.Join(',', languages), "--render-width=" + Math.Clamp(RenderWidth * (how?.Across ?? 1), 1000, 5000).ToString(CultureInfo.InvariantCulture) };
        if (pictures is not null) arguments.Add("--pictures=" + pictures);
        if (how?.Turns is { } turns) arguments.Add("--turns=" + turns.ToString(CultureInfo.InvariantCulture));
        if (how?.MaxSide > 0) arguments.Add("--max-side=" + how.MaxSide.ToString(CultureInfo.InvariantCulture));
        return arguments;
    }

    private static string List(IEnumerable<int> pages) => string.Join(',', pages.Select(page => page.ToString(CultureInfo.InvariantCulture)));

    /// <summary>LaminaPDF's drawing of the pages where Vision found hardly a word, read instead when it has clearly more.</summary>
    private sealed class OtherDrawing(MacVisionOcrProvider ocr, string path, string? pictures, MacReadOptions? how) : IDisposable
    {
        private LaminaPages? _document;
        private bool _opened;

        public async Task<MacPageReading> ReadAsync(MacPageReading page, CancellationToken ct)
        {
            if (!_opened) { _opened = true; _document = LaminaPages.Open(path, ct); }
            var turned = page.Rotation % 2 != 0;
            if (_document?.Draw(page.Page - 1, turned ? page.PixelHeight : page.PixelWidth, ct) is not { } image) return page;
            var folder = Path.Combine(ocr._dataDirectory, "Temp", "PdfTexts", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var drawn = Path.Combine(folder, "page.bmp");
                WriteBitmap(image, drawn);
                MacPageReading? again = null;
                await ocr.RunLinesAsync(ocr.ReadArguments(drawn, pictures is null ? null : folder, how), line => again = JsonSerializer.Deserialize<MacPageReading>(line, LineJson), ct).ConfigureAwait(false);
                if (again is null || again.Words < FewWords || again.Words <= page.Words * 2) return page;
                OcrLog.Info($"Página {page.Page} de {path}: dibujada con LaminaPDF ({again.Words} palabras en vez de {page.Words})");
                if (pictures is not null) File.Copy(Path.Combine(folder, "1.jpg"), Path.Combine(pictures, page.Page + ".jpg"), overwrite: true);
                again.Page = page.Page;
                again.Redrawn = true;
                return again;
            }
            finally { DeleteFolder(folder); }
        }

        public void Dispose() => _document?.Dispose();
    }

    /// <summary>A 32-bit BMP, the simplest thing ImageIO reads.</summary>
    private static void WriteBitmap(RenderedImage image, string path)
    {
        var size = image.Width * image.Height * 4;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((byte)'B'); writer.Write((byte)'M');
        writer.Write(54 + size); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(image.Width); writer.Write(-image.Height); // negative: the first row is the top one
        writer.Write((short)1); writer.Write((short)32); writer.Write(0); writer.Write(size); writer.Write(2835); writer.Write(2835); writer.Write(0); writer.Write(0);
        var row = new byte[size];
        for (var i = 0; i < size; i += 4) { row[i] = image.Rgba[i + 2]; row[i + 1] = image.Rgba[i + 1]; row[i + 2] = image.Rgba[i]; row[i + 3] = 255; }
        writer.Write(row);
    }

    private static void DeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Runs the helper and hands over each line as it comes. It is stopped when cancelled, when a line throws or after five minutes without one.</summary>
    private async Task RunLinesAsync(IEnumerable<string> arguments, Action<string> line, CancellationToken ct, string? password = null)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Vision está disponible en macOS.");
        EnsureHelper(ct);
        var start = new ProcessStartInfo(_helperPath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = !string.IsNullOrEmpty(password), CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar Vision.");
        var finished = false;
        try
        {
            if (!string.IsNullOrEmpty(password))
            {
                await process.StandardInput.WriteAsync(password).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            while (true)
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
                patience.CancelAfter(TimeSpan.FromMinutes(5));
                string? text;
                try { text = await process.StandardOutput.ReadLineAsync(patience.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Vision lleva cinco minutos sin responder."); }
                if (text is null) break;
                line(text);
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var problem = (await error.ConfigureAwait(false)).Trim();
            if (process.ExitCode != 0) throw new InvalidOperationException(problem.Length == 0 ? $"AnaquelMacOcr terminó con código {process.ExitCode}." : problem);
            finished = true;
        }
        finally
        {
            if (!finished) try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }
}
