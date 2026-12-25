using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scrinium.Search.Extraction;

namespace Anaquel.Mac;

/// <summary>Uses Apple's Vision framework through a tiny Swift helper. Source files are never modified.</summary>
internal sealed partial class MacVisionOcrProvider : IOcrProvider
{
    public static IReadOnlyCollection<string> ImageExtensions { get; } = new[] { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".gif", ".heic", ".heif" };
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".gif", ".heic", ".heif" };
    private readonly string _dataDirectory;
    private readonly string _cacheDirectory;
    private readonly string _helperPath;
    private readonly string _sourcePath;
    private readonly object _compileLock = new();
    private readonly SemaphoreSlim _ocrGate = new(1, 1);
    public bool Enabled { get; set; } = true;
    public bool Spanish { get; set; } = true;
    public bool English { get; set; } = true;
    public bool French { get; set; }

    /// <summary>The active OCR languages (two-letter keys, see <see cref="MacOcrLanguages"/>); when empty, the three flags above are used.</summary>
    public IReadOnlyList<string>? Active { get; set; }

    private static readonly AsyncLocal<string?> ForcedLanguage = new();

    /// <summary>
    /// «OCR en un idioma concreto»: until disposed, the OCR started from this flow of work uses only that language, without detecting. Other work running
    /// at the same time (OCR while indexing) keeps the active languages.
    /// </summary>
    public IDisposable ForceLanguage(string key)
    {
        var previous = ForcedLanguage.Value;
        ForcedLanguage.Value = key;
        return new Restore(() => ForcedLanguage.Value = previous);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private List<string> LanguageCodes()
    {
        if (ForcedLanguage.Value is { } forced && MacOcrLanguages.VisionCode(forced) is { } code) return new List<string> { code };
        return MacOcrLanguages.Effective(Active, Spanish, English, French)
            .Select(MacOcrLanguages.VisionCode).Where(value => value is not null).Cast<string>().ToList();
    }
    public int MaxPages { get; set; }
    public int RenderWidth { get; set; } = 2200;
    public int ScanThickness { get; set; } = 1;
    public int ScanBackground { get; set; } = 1;
    public bool ScanRemoveSpecks { get; set; } = true;
    /// <summary>Optional last-moment source-read policy supplied by the app shell.</summary>
    public Func<string, bool>? CanReadSource { get; set; }

    public MacVisionOcrProvider(string dataDirectory)
    {
        _dataDirectory = dataDirectory;
        _cacheDirectory = Path.Combine(dataDirectory, "OcrCache");
        _helperPath = Path.Combine(dataDirectory, "Tools", "AnaquelMacOcr");
        _sourcePath = Path.Combine(AppContext.BaseDirectory, "MacVisionOcr.swift");
        CleanupPasswordPreviewFiles();
        CleanupPdfOrganizerFiles();
    }

    public bool CanProvide(string path) => SupportedExtensions.Contains(Path.GetExtension(path)) && (Enabled || File.Exists(CachePath(path)));
    public static bool SupportsPath(string path) => SupportedExtensions.Contains(Path.GetExtension(path));

    public string? GetText(string path)
    {
        if (!SupportsPath(path)) return null;
        var cache = CachePath(path);
        if (File.Exists(cache))
        {
            try { return File.ReadAllText(cache, Encoding.UTF8); }
            catch (IOException) { }
        }
        if (!Enabled || !OperatingSystem.IsMacOS()) return null;

        try { return RecognizeNow(path); }
        catch (Exception ex)
        {
            Debug.WriteLine($"OCR de '{path}' no disponible: {ex.Message}");
            return null;
        }
    }

    /// <summary>Explicit OCR action; unlike automatic indexing this runs even when automatic OCR is disabled.</summary>
    public string RecognizeNow(string path)
    {
        if (!SupportsPath(path)) throw new NotSupportedException("El OCR admite PDF, PNG, JPEG, TIFF, BMP, HEIC y HEIF.");
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Vision está disponible en macOS.");
        EnsureReadableSources(new[] { path });
        _ocrGate.Wait();
        try
        {
            EnsureReadableSources(new[] { path });
            var cachePath = CachePath(path);
            var text = Execute(path, json: false).Trim();
            var currentCachePath = CachePath(path);
            OcrCachePolicy.EnsureSourcesUnchanged(new[] { path }, new[] { cachePath }, new[] { currentCachePath });
            CacheResult(cachePath, text);
            return text;
        }
        finally { _ocrGate.Release(); }
    }

    public MacOcrDocument RecognizeDetailedNow(string path, string? password = null,
        CancellationToken cancellationToken = default)
        => RecognizeDetailedNow(new[] { path }, password, cancellationToken);

    public MacOcrDocument RecognizeDetailedNow(IReadOnlyList<string> paths, string? password = null,
        CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0 || paths.Any(path => !SupportsPath(path))) throw new NotSupportedException("El OCR admite PDF e imágenes compatibles.");
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Vision está disponible en macOS.");
        cancellationToken.ThrowIfCancellationRequested();
        _ocrGate.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureReadableSources(paths);
            var cachePaths = password is null ? paths.Select(path => CachePath(path, cancellationToken)).ToArray() : Array.Empty<string>();
            var json = Execute(paths, json: true, password: password, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var document = JsonSerializer.Deserialize<MacOcrDocument>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Vision devolvió un resultado OCR vacío.");
            cancellationToken.ThrowIfCancellationRequested();
            if (password is null)
            {
                var currentCachePaths = paths.Select(path => CachePath(path, cancellationToken)).ToArray();
                OcrCachePolicy.EnsureSourcesUnchanged(paths, cachePaths, currentCachePaths);
                if (paths.Count == 1)
                {
                    if (document.Pages.All(page => page.IsReadable))
                        CacheResult(cachePaths[0], string.Join(Environment.NewLine + Environment.NewLine, document.Pages.Select(p => p.Text).Where(t => !string.IsNullOrWhiteSpace(t))));
                }
                else
                    for (var i = 0; i < Math.Min(paths.Count, document.Pages.Count); i++)
                        if (document.Pages[i].IsReadable) CacheResult(cachePaths[i], document.Pages[i].Text);
            }
            return document;
        }
        finally { _ocrGate.Release(); }
    }

    /// <summary>A name next to the result that the file list and the synchronised folders leave out.</summary>
    private static string HiddenBeside(string outputPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath))!, "." + Guid.NewGuid().ToString("N") + ".tmp.pdf");

    public string RenderPdfPage(string path, int pageNumber, int maxDimension, string? password = null)
        => RenderPdfPage(path, pageNumber, maxDimension, password, CancellationToken.None, null);

    public string RenderPdfPage(string path, int pageNumber, int maxDimension, string? password, CancellationToken cancellationToken)
        => RenderPdfPage(path, pageNumber, maxDimension, password, cancellationToken, null);

    public string RenderPdfPage(string path, int pageNumber, int maxDimension, string? password,
        CancellationToken cancellationToken, string? highlightQuery)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureReadableSources(new[] { path });
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("La vista integrada admite archivos PDF.");
        if (pageNumber < 1) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (maxDimension is < 256 or > 4096) throw new ArgumentOutOfRangeException(nameof(maxDimension));
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PDFKit está disponible en macOS.");

        var info = new FileInfo(path);
        var query = string.IsNullOrWhiteSpace(highlightQuery) ? null : highlightQuery.Trim();
        var identity = $"{Path.GetFullPath(path)}\n{info.Length}\n{info.LastWriteTimeUtc.Ticks}\n{ComputeContentHash(path, cancellationToken)}\n{pageNumber}\n{maxDimension}\n{query}";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        var protectedDocument = !string.IsNullOrEmpty(password);
        var output = protectedDocument
            ? Path.Combine(_dataDirectory, "Temp", "PdfPreview", Guid.NewGuid().ToString("N") + ".png")
            : Path.Combine(_dataDirectory, "PdfPreviewCache", key + ".png");
        if (!protectedDocument && File.Exists(output)) return output;

        _ocrGate.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!protectedDocument && File.Exists(output)) return output;
            EnsureHelper(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureReadableSources(new[] { path });
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp.png";
            try
            {
                var start = new ProcessStartInfo(_helperPath)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                start.ArgumentList.Add("--render-pdf");
                start.ArgumentList.Add(path);
                start.ArgumentList.Add(pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
                start.ArgumentList.Add(temporary);
                start.ArgumentList.Add(maxDimension.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (query is not null) start.ArgumentList.Add("--highlight-query=" + query);
                if (protectedDocument) start.ArgumentList.Add("--password-stdin");
                start.RedirectStandardInput = protectedDocument;
                using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar PDFKit.");
                if (protectedDocument)
                {
                    process.StandardInput.Write(password);
                    process.StandardInput.Close();
                }
                var errorTask = process.StandardError.ReadToEndAsync();
                var outputTask = process.StandardOutput.ReadToEndAsync();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                try
                {
                    process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                    try { process.WaitForExit(2000); } catch (InvalidOperationException) { }
                    try { _ = outputTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                    try { _ = errorTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                    if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
                    throw new TimeoutException("La representación de la página superó dos minutos.");
                }
                var error = errorTask.GetAwaiter().GetResult().Trim();
                _ = outputTask.GetAwaiter().GetResult();
                cancellationToken.ThrowIfCancellationRequested();
                if (process.ExitCode != 0 || !File.Exists(temporary))
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "PDFKit no pudo representar la página." : error);
                File.Move(temporary, output, overwrite: true);
                return output;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { _ocrGate.Release(); }
    }

    /// <summary>
    /// The thumbnails of all the pages, in one PDFKit process: <paramref name="ready"/> gets each one (page number and PNG) as soon as it is drawn, on a
    /// background thread. A page that cannot be drawn is skipped. It does not wait for an OCR in progress.
    /// </summary>
    public async Task RenderPdfThumbnailsAsync(string path, string? password, Action<int, byte[]> ready, CancellationToken ct, int maxDimension = 280)
    {
        EnsureReadableSources(new[] { path });
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("La organización de páginas admite archivos PDF.");
        if (maxDimension is < 128 or > 1024) throw new ArgumentOutOfRangeException(nameof(maxDimension));

        var directory = Path.Combine(_dataDirectory, "Temp", "PdfOrganizer", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var arguments = new List<string> { "--render-pdf-thumbnails", path, directory, maxDimension.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (!string.IsNullOrEmpty(password)) arguments.Add("--password-stdin");
            await RunLinesAsync(arguments, line =>
            {
                if (!int.TryParse(line, out var page)) return;
                var file = Path.Combine(directory, $"{page:000000}.png");
                ready(page, File.ReadAllBytes(file));
                File.Delete(file);
            }, ct, password).ConfigureAwait(false);
        }
        finally { DeleteFolder(directory); }
    }

    public IReadOnlyList<int> FindPdfPages(string path, string query, string password)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PDFKit está disponible en macOS.");
        EnsureReadableSources(new[] { path });
        var json = Execute(new[] { "--find-pdf-pages", path, query }, json: false, password: password);
        return JsonSerializer.Deserialize<List<int>>(json) ?? new List<int>();
    }

    /// <param name="kind">«highlight», «underline» or «strikeOut»: the kind of markup annotation, one per line of each match.</param>
    public int CreateHighlightedPdf(string path, string query, string outputPath, string color = "yellow", string kind = "highlight")
    {
        EnsureReadableSources(new[] { path });
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("La anotación admite archivos PDF.");
        if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Escribe el texto que quieres resaltar.", nameof(query));
        if (SamePath(path, outputPath)) throw new InvalidOperationException("La anotación siempre se guarda en una copia.");
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PDFKit está disponible en macOS.");
        if (File.Exists(outputPath) || Directory.Exists(outputPath)) throw new IOException("Ya existe el archivo de destino.");

        var temporaryPath = HiddenBeside(outputPath);
        _ocrGate.Wait();
        try
        {
            EnsureHelper();
            EnsureReadableSources(new[] { path });
            var start = new ProcessStartInfo(_helperPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("--highlight-pdf");
            start.ArgumentList.Add(path);
            start.ArgumentList.Add(query);
            start.ArgumentList.Add(temporaryPath);
            start.ArgumentList.Add("--highlight-color=" + (MacPdfHighlightPalette.IsHexColor(color)
                ? color.ToUpperInvariant()
                : MacPdfHighlightPalette.HighlightColors.Contains(color, StringComparer.OrdinalIgnoreCase)
                    ? color.ToLowerInvariant()
                    : "yellow"));
            start.ArgumentList.Add("--markup-kind=" + (kind is "underline" or "strikeOut" ? kind : "highlight"));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar PDFKit.");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5 * 60 * 1000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("La anotación superó cinco minutos.");
            }
            var stdout = outputTask.GetAwaiter().GetResult().Trim();
            var stderr = errorTask.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0 || !File.Exists(temporaryPath))
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? "PDFKit no pudo guardar los resaltados." : stderr);
            }
            File.Move(temporaryPath, outputPath);
            return int.TryParse(stdout, out var count) ? count : 0;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            finally { _ocrGate.Release(); }
        }
    }

    public void CreatePdfNote(string path, int pageNumber, string note, string outputPath, string textColor = "system", int fontSize = 13)
    {
        EnsureReadableSources(new[] { path });
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("La anotación admite archivos PDF.");
        if (pageNumber < 1) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (string.IsNullOrWhiteSpace(note)) throw new ArgumentException("La nota no puede estar vacía.", nameof(note));
        if (SamePath(path, outputPath)) throw new InvalidOperationException("La anotación siempre se guarda en una copia.");
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PDFKit está disponible en macOS.");
        if (File.Exists(outputPath) || Directory.Exists(outputPath)) throw new IOException("Ya existe el archivo de destino.");

        var temporaryPath = HiddenBeside(outputPath);
        _ocrGate.Wait();
        try
        {
            EnsureHelper();
            EnsureReadableSources(new[] { path });
            var start = new ProcessStartInfo(_helperPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("--note-pdf");
            start.ArgumentList.Add(path);
            start.ArgumentList.Add(pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(note);
            start.ArgumentList.Add(temporaryPath);
            start.ArgumentList.Add("--note-color=" + (MacPdfHighlightPalette.IsHexColor(textColor)
                ? textColor.ToUpperInvariant()
                : MacPdfHighlightPalette.NoteColors.Contains(textColor, StringComparer.OrdinalIgnoreCase)
                    ? textColor.ToLowerInvariant()
                    : "system"));
            start.ArgumentList.Add("--note-size=" + Math.Clamp(fontSize, 8, 36).ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar PDFKit.");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5 * 60 * 1000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("La anotación superó cinco minutos.");
            }
            var stdout = outputTask.GetAwaiter().GetResult().Trim();
            var stderr = errorTask.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0 || !File.Exists(temporaryPath))
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? "PDFKit no pudo guardar la nota." : stderr);
            }
            if (!int.TryParse(stdout, out var count) || count != 1) throw new InvalidDataException("PDFKit no confirmó el guardado de la nota.");
            File.Move(temporaryPath, outputPath);
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            finally { _ocrGate.Release(); }
        }
    }

    public int CreatePdfInk(string path, int pageNumber, IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, string outputPath,
        string color = "red", int thickness = 3)
    {
        EnsureReadableSources(new[] { path });
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("La anotación admite archivos PDF.");
        if (strokes.Count is < 1 or > 200 || strokes.Any(stroke => stroke.Count is < 2 or > 10000 || stroke.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y) || point.X is < 0 or > 1 || point.Y is < 0 or > 1)))
            throw new ArgumentException("Los trazos no contienen coordenadas válidas.", nameof(strokes));
        if (pageNumber < 1) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (SamePath(path, outputPath)) throw new InvalidOperationException("La anotación siempre se guarda en una copia.");
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PDFKit está disponible en macOS.");
        if (File.Exists(outputPath) || Directory.Exists(outputPath)) throw new IOException("Ya existe el archivo de destino.");

        var temporaryPath = HiddenBeside(outputPath);
        var serialized = JsonSerializer.Serialize(strokes.Select(stroke => stroke.Select(point => new[] { point.X, point.Y })));
        _ocrGate.Wait();
        try
        {
            EnsureHelper();
            EnsureReadableSources(new[] { path });
            var start = new ProcessStartInfo(_helperPath)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            };
            start.ArgumentList.Add("--ink-pdf");
            start.ArgumentList.Add(path);
            start.ArgumentList.Add(pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(temporaryPath);
            start.ArgumentList.Add(MacPdfHighlightPalette.IsHexColor(color)
                ? color.ToUpperInvariant()
                : MacPdfHighlightPalette.InkColors.Contains(color, StringComparer.OrdinalIgnoreCase)
                    ? color.ToLowerInvariant()
                    : "red");
            start.ArgumentList.Add(Math.Clamp(thickness, 1, 24).ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(serialized);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar PDFKit.");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5 * 60 * 1000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("La anotación superó cinco minutos."); }
            var stdout = outputTask.GetAwaiter().GetResult().Trim();
            var stderr = errorTask.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0 || !File.Exists(temporaryPath)) throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? "PDFKit no pudo guardar los trazos." : stderr);
            if (!int.TryParse(stdout, out var count) || count != strokes.Count) throw new InvalidDataException("PDFKit no confirmó todos los trazos.");
            File.Move(temporaryPath, outputPath);
            return count;
        }
        finally { try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } finally { _ocrGate.Release(); } }
    }

    private string Execute(string path, bool json) => Execute(new[] { path }, json, null, CancellationToken.None);

    private static bool SamePath(string left, string right)
    {
        return PathSemantics.PathsEqual(left, right);
    }

    private string Execute(IReadOnlyList<string> paths, bool json, string? password = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureHelper(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!(paths.Count == 3 && string.Equals(paths[0], "--find-pdf-pages", StringComparison.Ordinal)))
            EnsureReadableSources(paths);
        var start = new ProcessStartInfo(_helperPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = !string.IsNullOrEmpty(password),
            CreateNoWindow = true,
        };
        var pdfPageSearch = paths.Count == 3 && string.Equals(paths[0], "--find-pdf-pages", StringComparison.Ordinal);
        if (pdfPageSearch)
        {
            foreach (var argument in paths) start.ArgumentList.Add(argument);
        }
        else
        {
            if (json) start.ArgumentList.Add("--json");
            var languages = LanguageCodes();
            if (languages.Count == 0) throw new InvalidOperationException("Selecciona al menos un idioma en la configuración de OCR.");
            start.ArgumentList.Add("--languages=" + string.Join(',', languages));
            start.ArgumentList.Add("--max-pages=" + Math.Clamp(MaxPages, 0, 100_000).ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--render-width=" + Math.Clamp(RenderWidth, 1000, 5000).ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var path in paths) start.ArgumentList.Add(path);
        }
        if (!string.IsNullOrEmpty(password)) start.ArgumentList.Add("--password-stdin");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar Vision.");
        if (!string.IsNullOrEmpty(password))
        {
            process.StandardInput.Write(password);
            process.StandardInput.Close();
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try { process.WaitForExit(2000); } catch (InvalidOperationException) { }
            try { _ = outputTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            try { _ = errorTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            throw new TimeoutException("El OCR superó el límite de diez minutos.");
        }
        var output = outputTask.GetAwaiter().GetResult();
        var error = errorTask.GetAwaiter().GetResult().Trim();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"AnaquelMacOcr terminó con código {process.ExitCode}." : error);
        return output;
    }

    private void CacheResult(string cachePath, string text) => PrivateFile.Write(cachePath, text);

    private void EnsureReadableSources(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!SafePaths.IsSafeSource(path))
                throw new IOException($"No se abrió «{Path.GetFileName(path)}»: la ruta no existe o atraviesa un enlace simbólico.");
            if (CanReadSource is not null && !CanReadSource(path))
                throw new UnauthorizedAccessException($"La política cloud no autoriza leer «{Path.GetFileName(path)}» para OCR.");
        }
    }

    private string CachePath(string path) => CachePath(path, CancellationToken.None);

    private string CachePath(string path, CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(path);
            // Size and modification time are fast but not a content identity: sync clients,
            // restores, or callers can replace a file while preserving both. Hash the source
            // so a cached OCR result can never outlive different bytes at the same path.
            var contentHash = ComputeContentHash(path, cancellationToken);
            return CachePath(path, info.Length, info.LastWriteTimeUtc.Ticks, contentHash);
        }
        catch (OperationCanceledException) { throw; }
        catch { return Path.Combine(_cacheDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))) + ".txt"); }
    }

    private string CachePath(string path, long size, long ticks, string contentHash)
    {
        var identity = $"{Path.GetFullPath(path)}\n{size}\n{ticks}\n{contentHash}\n{string.Join(",", LanguageCodes())}\n{MaxPages}\n{RenderWidth}";
        return Path.Combine(_cacheDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".txt");
    }

    private static string ComputeContentHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string ComputeContentHash(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private void CleanupPasswordPreviewFiles()
    {
        var directory = Path.Combine(_dataDirectory, "Temp", "PdfPreview");
        try
        {
            if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var file in Directory.EnumerateFiles(directory, "*.png"))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine("No se pudieron limpiar algunas previsualizaciones PDF temporales: " + ex.Message);
        }
    }

    private void CleanupPdfOrganizerFiles()
    {
        var directory = Path.Combine(_dataDirectory, "Temp", "PdfOrganizer");
        try
        {
            if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var file in Directory.EnumerateFiles(child, "*.png"))
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) File.Delete(file);
                if (!Directory.EnumerateFileSystemEntries(child).Any()) Directory.Delete(child);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine("No se pudieron limpiar algunas miniaturas temporales PDF: " + ex.Message);
        }
    }

    /// <summary>
    /// The neural engine keeps the reading model ready by who signed the program, and what the linker signs counts as nobody: the helpers of two applications
    /// (or of two data folders) threw each other's model out, and with both reading, pages failed. A name of its own for each one.
    /// </summary>
    private void Sign(string helper)
    {
        var name = "com.rfog.Scrinium.vision." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_helperPath)))[..12];
        var start = new ProcessStartInfo("/usr/bin/codesign") { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[] { "--force", "--sign", "-", "--identifier", name, helper }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        var error = process?.StandardError.ReadToEnd();
        process?.WaitForExit();
        if (process?.ExitCode != 0) OcrLog.Warn("No se pudo firmar el auxiliar de Vision: " + error); // it reads the same, only slower beside another
    }

    /// <summary>One for all: it is a process that waits, and it ends when its input is closed with the application.</summary>
    private MacSpelling? _spelling;
    private MacSpelling Spelling => LazyInitializer.EnsureInitialized(ref _spelling, () => new MacSpelling(() =>
    {
        var helper = Path.Combine(Path.GetDirectoryName(_helperPath)!, "ScriniumMacSpelling");
        EnsureHelper(Path.Combine(AppContext.BaseDirectory, "MacSpelling.swift"), helper, CancellationToken.None);
        return helper;
    }));

    private void EnsureHelper(CancellationToken cancellationToken = default) => EnsureHelper(_sourcePath, _helperPath, cancellationToken);

    private void EnsureHelper(string source, string helper, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(source)) throw new FileNotFoundException("No se encuentra el código de un auxiliar.", source);
        var stampPath = helper + ".sha256";
        var sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        bool IsCurrent()
        {
            try { return File.Exists(helper) && File.ReadAllText(stampPath).Trim().Equals(sourceHash, StringComparison.Ordinal); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        if (IsCurrent()) return;
        lock (_compileLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsCurrent()) return;
            Directory.CreateDirectory(Path.GetDirectoryName(helper)!);
            var moduleCache = Path.Combine(_dataDirectory, "Temp", "SwiftModuleCache");
            Directory.CreateDirectory(moduleCache);
            var temporaryHelper = helper + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var start = new ProcessStartInfo("/usr/bin/xcrun")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("swiftc");
            start.ArgumentList.Add("-module-cache-path");
            start.ArgumentList.Add(moduleCache);
            start.ArgumentList.Add("-O");
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add(temporaryHelper);
            start.ArgumentList.Add(source);
            try
            {
                using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar swiftc.");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
                try
                {
                    process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                    try { process.WaitForExit(2000); } catch (InvalidOperationException) { }
                    try { _ = outputTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                    try { _ = errorTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                    if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
                    throw new TimeoutException("La compilación de un auxiliar superó dos minutos.");
                }
                var error = errorTask.GetAwaiter().GetResult();
                if (process.ExitCode != 0) throw new InvalidOperationException($"No se pudo compilar un auxiliar: {error}\n{outputTask.GetAwaiter().GetResult()}");
                Sign(temporaryHelper);
                File.Move(temporaryHelper, helper, overwrite: true);
                File.WriteAllText(stampPath, sourceHash, new UTF8Encoding(false));
            }
            finally { try { if (File.Exists(temporaryHelper)) File.Delete(temporaryHelper); } catch (IOException) { } }
        }
    }
}

internal sealed class MacOcrDocument
{
    public List<MacOcrPage> Pages { get; set; } = new();
    public int UnreadablePages { get; set; }
}
internal sealed class MacOcrPage
{
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
    public string Text { get; set; } = "";
    public int Rotation { get; set; }
    public int SourceIndex { get; set; } = -1;
    public bool IsReadable { get; set; } = true;
    public List<MacOcrLine> Lines { get; set; } = new();
}
internal sealed class MacOcrLine
{
    public string Text { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}
