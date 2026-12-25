using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Feeds;
using Scrinium.Ocr;
using Scrinium.Search.Extraction;
using Scrinium.Search.Scan;

namespace Anaquel.Mac;

internal sealed partial class MacVisionOcrProvider
{
    /// <summary>The pages drawn by CoreGraphics and read by Vision, for <see cref="OcrProcess"/>.</summary>
    internal IPageEngine PageEngine => new VisionPageEngine(this);

    private sealed class VisionPageEngine(MacVisionOcrProvider ocr) : IPageEngine
    {
        public string Name => "macOS";
        public IScanCodec Jpeg => MacScanPdf.Jpeg;
        public ISpelling Spelling => ocr.Spelling;
        public IReadOnlyList<string> Installed() => MacOcrLanguages.Known.Select(known => known.Key).ToList();

        public Task<IPageSource> OpenAsync(string path, CancellationToken ct) => Task.Run<IPageSource>(() =>
        {
            MacSearchablePdfWriter.EnsureFonts();
            path = Path.GetFullPath(path);
            ocr.EnsureReadableSources(new[] { path });
            if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) return new ImageSource(ocr, path);
            using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            var widths = document.Pages.Cast<PdfSharp.Pdf.PdfPage>().Select(page =>
            {
                var seen = PdfNewLayer.SeenBox(page); // the part the helper draws
                return (page.Rotate % 180 != 0 ? seen.Height : seen.Width) / 72.0;
            }).ToList();
            return new PdfSource(ocr, path, widths);
        }, ct);
    }

    /// <summary>What a request asks for. Vision turns to the left, and the process counts to the right.</summary>
    private static MacReadOptions OptionsFor(ReadRequest request, int maxSide) =>
        new() { Languages = request.Languages, Turns = request.Turns is { } turns ? (4 - turns) % 4 : null, MaxSide = maxSide, Across = request.Across };

    private async Task<ReadPage> ReadOneAsync(string path, int page, int maxSide, ReadRequest request, CancellationToken ct)
    {
        MacPageReading? read = null;
        // The first time of all, the system takes half a minute to prepare the model, and while it does so for another program every reading of this process fails,
        // however long it waits. A new process reads.
        for (var tries = 0; read is null; tries++)
        {
            try { await ReadPagesAsync(path, new[] { page + 1 }, null, found => read = found, ct, OptionsFor(request, maxSide)).ConfigureAwait(false); break; }
            catch (InvalidOperationException ex) when (tries < 3 && ex.Message.Contains("Vision no pudo leer", StringComparison.Ordinal))
            {
                OcrLog.Warn($"Página {page + 1} de {path}: {ex.Message} Se vuelve a intentar.");
                await Task.Delay(TimeSpan.FromSeconds(5 * (tries + 1)), ct).ConfigureAwait(false);
            }
        }
        if (read is null) throw new InvalidDataException("Vision no devolvió la página.");
        // Vision reads several languages at once and does not say which one it was
        var best = request.Languages.Select(key => (Key: key, Name: MacOcrLanguages.NameOf(key).ToLowerInvariant())).Select(known => (known.Key, known.Name, Score: LanguageGuess.Score(read.Text, known.Name)))
            .OrderByDescending(known => known.Score).First();
        return new ReadPage
        {
            Reading = new PageReading
            {
                Text = read.Text, WordCount = read.Words, PixelWidth = read.PixelWidth, Turns = (4 - read.Rotation % 4) % 4,
                Words = read.Lines.Select(line => new ScanWord { Text = line.Text, X = line.X, Y = line.Y, Width = line.Width, Height = line.Height }).ToList(),
                LineStarts = Enumerable.Range(0, read.Lines.Count).ToList(),
                Language = best.Key, LanguageName = best.Name, Confident = best.Score * read.Words >= ConfidentWords, Redrawn = read.Redrawn,
            },
        };
    }

    /// <summary>Common words of its language found on a page from which it is taken as well read, as on Windows.</summary>
    private const double ConfidentWords = 12;

    private sealed class ImageSource(MacVisionOcrProvider ocr, string path) : IPageSource
    {
        public int PageCount => 1;
        public double WidthInches(int page) => 0;

        public Task<PagePicture> DrawAsync(int page, int width, CancellationToken ct) => Task.Run<PagePicture>(() =>
        {
            var image = ocr.LoadScan(path, 0, ct, out var asStored, Math.Max(width, MacScanPdf.MaxImageSide));
            return new RgbPicture(image, asStored);
        }, ct);

        public Task<ReadPage> ReadAsync(int page, int width, ReadRequest request, CancellationToken ct) => ocr.ReadOneAsync(path, page, MacScanPdf.MaxImageSide * Math.Min(request.Pages, 2), request, ct);
        public void Dispose() { }
    }

    private sealed class PdfSource(MacVisionOcrProvider ocr, string path, List<double> widths) : IPageSource
    {
        // Read in LaminaPDF's drawing, so that is how they are drawn from then on
        private readonly HashSet<int> _redrawn = new();

        public int PageCount => widths.Count;
        public double WidthInches(int page) => widths[page];
        public void DrawOtherwise(int page) => _redrawn.Add(page);

        public Task<PagePicture> DrawAsync(int page, int width, CancellationToken ct) => Task.Run<PagePicture>(() =>
        {
            if (width <= 0) width = Math.Clamp(ocr.RenderWidth, 1000, 5000);
            if (_redrawn.Contains(page))
            {
                using var other = LaminaPages.Open(path, ct);
                if (other?.Draw(page, width, ct) is { } drawn)
                {
                    var rgb = new byte[drawn.Width * drawn.Height * 3];
                    for (int from = 0, to = 0; to < rgb.Length; from += 4, to += 3) { rgb[to] = drawn.Rgba[from]; rgb[to + 1] = drawn.Rgba[from + 1]; rgb[to + 2] = drawn.Rgba[from + 2]; }
                    return new RgbPicture(new ScanImage { Rgb = rgb, Width = drawn.Width, Height = drawn.Height });
                }
            }
            return new RgbPicture(ocr.LoadPdfPage(path, page + 1, width, 0, ct));
        }, ct);

        public async Task<ReadPage> ReadAsync(int page, int width, ReadRequest request, CancellationToken ct)
        {
            var read = await ocr.ReadOneAsync(path, page, 0, request, ct).ConfigureAwait(false);
            if (read.Reading.Redrawn) _redrawn.Add(page); else _redrawn.Remove(page);
            return read;
        }

        public void Dispose() { }
    }
}
