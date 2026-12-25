using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;
using Scrinium.Drawing;
using Scrinium.Search.Scan;
using Windows.Media.Ocr;
using Windows.Storage;
using WPdf = Windows.Data.Pdf;

namespace Scrinium.Ocr
{
    internal sealed partial class OcrService
    {
        /// <summary>The pages drawn and read by Windows, for <see cref="OcrProcess"/>.</summary>
        public IPageEngine PageEngine => new WindowsPageEngine(this);

        static List<ScanWord> Words(OcrResult result) => result == null ? new List<ScanWord>() : result.Lines.SelectMany(l => l.Words)
            .Select(w => new ScanWord { Text = w.Text, X = w.BoundingRect.X, Y = w.BoundingRect.Y, Width = w.BoundingRect.Width, Height = w.BoundingRect.Height }).ToList();

        static List<int> LineStarts(OcrResult result)
        {
            var starts = new List<int>();
            var at = 0;
            foreach (var line in result?.Lines ?? Array.Empty<OcrLine>()) { starts.Add(at); at += line.Words.Count; }
            return starts;
        }

        sealed class WindowsPageEngine : IPageEngine
        {
            readonly OcrService _ocr;
            public WindowsPageEngine(OcrService ocr) { _ocr = ocr; }

            public string Name => "Windows";
            public IScanCodec Jpeg => OcrService.Jpeg;
            public ISpelling Spelling { get; } = new WindowsSpelling();

            /// <summary>Each one takes a core, and up to 1 GB while a big scan is turned and reduced: half of either is left for the rest.</summary>
            public int AtOnce { get; } = (int)Math.Clamp(Math.Min(Environment.ProcessorCount / 2, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 31), 1, 8);

            public IReadOnlyList<string> Installed() => Languages().Where(l => l.Installed).Select(l => l.Key).ToList();

            public async Task<IPageSource> OpenAsync(string path, CancellationToken ct)
            {
                path = Path.GetFullPath(path);
                if (!IsPdf(path)) return new ImageSource(_ocr, path);
                var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
                return new PdfSource(_ocr, path, await WPdf.PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false));
            }
        }

        sealed class BitmapPicture : PagePicture
        {
            readonly Bitmap _bitmap;
            public BitmapPicture(Bitmap bitmap, double dpi) { _bitmap = bitmap; Dpi = dpi; }

            public override int Width => _bitmap.Width;
            public override int Height => _bitmap.Height;

            public override ScanImage Turned(int turns, int maxSide)
            {
                using (var turned = Prepare(_bitmap, turns, maxSide))
                    return new ScanImage { Rgb = ToRgb(turned), Width = turned.Width, Height = turned.Height, Dpi = Dpi * Math.Max(turned.Width, turned.Height) / Math.Max(Width, Height) };
            }

            public override void Dispose() => _bitmap.Dispose();
        }

        /// <summary>What a request asks for, with the engines of Windows.</summary>
        (List<KeyValuePair<OcrLanguage, OcrEngine>> Engines, KeyValuePair<OcrLanguage, OcrEngine>? Likely) EnginesFor(ReadRequest request)
        {
            var one = request.Languages.Count == 1 ? request.Languages[0] : null;
            var engines = EnginesOf(request.Languages);
            if (engines.Count == 0) throw NoEngine(one);
            var at = engines.FindIndex(e => e.Key.Key == request.LikelyLanguage);
            return (engines, at < 0 ? null : engines[at]);
        }

        static PageReading ReadingOf(Upright upright, bool redrawn)
        {
            var words = Words(upright.Read.Result);
            return new PageReading
            {
                Text = upright.Read.Result?.Text ?? "", Words = words, LineStarts = LineStarts(upright.Read.Result), WordCount = words.Count, PixelWidth = upright.Read.PixelWidth, Turns = upright.Rotation,
                Language = upright.Read.Engine?.Key.Key ?? "", LanguageName = upright.Read.Engine?.Key.Name ?? "", Confident = upright.Confident.HasValue, Redrawn = redrawn,
            };
        }

        sealed class ImageSource : IPageSource
        {
            readonly OcrService _ocr;
            readonly string _path;
            public ImageSource(OcrService ocr, string path) { _ocr = ocr; _path = path; }

            public int PageCount => 1;
            public double WidthInches(int page) => 0;

            BitmapPicture Load(out Bitmap bitmap)
            {
                try { bitmap = new Bitmap(_path); }
                catch (ArgumentException ex) { throw new InvalidOperationException("no es una imagen que se pueda leer", ex); } // all it says is «Parameter is not valid»
                return new BitmapPicture(bitmap, bitmap.HorizontalResolution);
            }

            public Task<PagePicture> DrawAsync(int page, int width, CancellationToken ct) => Task.FromResult<PagePicture>(Load(out _));

            public async Task<ReadPage> ReadAsync(int page, int width, ReadRequest request, CancellationToken ct)
            {
                var (engines, likely) = _ocr.EnginesFor(request);
                var picture = Load(out var bitmap);
                try
                {
                    var read = await ReadUprightAsync(bitmap, engines, likely, request.LikelyTurns, ct, request.Turns, request.Pages).ConfigureAwait(false);
                    return new ReadPage { Reading = ReadingOf(read, false), Picture = picture };
                }
                catch { picture.Dispose(); throw; }
            }

            public void Dispose() { }
        }

        sealed class PdfSource : IPageSource
        {
            readonly OcrService _ocr;
            readonly string _path;
            readonly WPdf.PdfDocument _viewer;
            readonly PageReader _reader;

            // Read in LaminaPDF's drawing, so that is how they are drawn from then on: Windows leaves their letters out
            readonly HashSet<int> _redrawn = new HashSet<int>();

            public PdfSource(OcrService ocr, string path, WPdf.PdfDocument viewer) { _ocr = ocr; _path = path; _viewer = viewer; _reader = new PageReader(ocr, path); }

            public int PageCount => (int)_viewer.PageCount;

            /// <summary>PdfPage.Size is in DIPs (96 per inch) and already turned by /Rotate.</summary>
            public double WidthInches(int page) { using (var wpage = _viewer.GetPage((uint)page)) return wpage.Size.Width / 96.0; }

            public void DrawOtherwise(int page) { lock (_redrawn) _redrawn.Add(page); }

            public async Task<PagePicture> DrawAsync(int page, int width, CancellationToken ct)
            {
                using (var wpage = _viewer.GetPage((uint)page))
                {
                    bool redrawn;
                    lock (_redrawn) redrawn = _redrawn.Contains(page);
                    if (redrawn && _reader.Draw(page, _ocr.RenderWidth(wpage, width), ct) is Bitmap other) return new BitmapPicture(other, 0);
                    try { return new BitmapPicture(await _ocr.RenderPageAsync(_path, wpage, ct, width).ConfigureAwait(false), 0); }
                    catch (DrawingUnavailableException)
                    {
                        if (_reader.Draw(page, _ocr.RenderWidth(wpage, width), ct) is Bitmap instead) return new BitmapPicture(instead, 0);
                        throw;
                    }
                }
            }

            public async Task<ReadPage> ReadAsync(int page, int width, ReadRequest request, CancellationToken ct)
            {
                var (engines, likely) = _ocr.EnginesFor(request);
                using (var wpage = _viewer.GetPage((uint)page))
                {
                    var drawn = await _reader.ReadAsync(wpage, page, width, engines, likely, request.LikelyTurns, ct, request.Turns, request.Pages).ConfigureAwait(false);
                    lock (_redrawn) if (drawn.Redrawn) _redrawn.Add(page); else _redrawn.Remove(page);
                    return new ReadPage { Reading = ReadingOf(drawn.Read, drawn.Redrawn), Picture = new BitmapPicture(drawn.Picture, 0) };
                }
            }

            public void Dispose() => _reader.Dispose();
        }
    }
}
