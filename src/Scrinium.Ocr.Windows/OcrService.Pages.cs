using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;
using Scrinium.Search.Extraction;
using Windows.Media.Ocr;
using Windows.Storage;
using WPdf = Windows.Data.Pdf;

namespace Scrinium.Ocr
{
    internal sealed partial class OcrService
    {
        /// <summary>A page drawn and read the right way up.</summary>
        sealed class DrawnPage : IDisposable
        {
            public Bitmap Picture;
            public Upright Read;

            /// <summary>Windows left its text out, or did not come back from it, and the picture is LaminaPDF's.</summary>
            public bool Redrawn;

            /// <summary>Hardly a word was read.</summary>
            public bool Empty => Words(Read) < FewWords;
            public void Dispose() => Picture.Dispose();
        }

        const int FewWords = 10;

        static int Words(Upright read) => read.Read.Result?.Lines.Sum(l => l.Words.Count) ?? 0;

        /// <summary>Reads the pages of one PDF. Windows draws them, and LaminaPDF those that come out with no text and that it draws differently.</summary>
        sealed class PageReader : IDisposable
        {
            readonly OcrService _ocr;
            readonly string _path;
            LaminaPages _other;
            bool _opened;
            readonly object _drawing = new object(); // several pages may be being read

            public PageReader(OcrService ocr, string path) { _ocr = ocr; _path = path; }

            /// <param name="index">Zero-based.</param>
            /// <param name="pixelWidth">0 = the width the OCR reads.</param>
            public async Task<DrawnPage> ReadAsync(WPdf.PdfPage page, int index, int pixelWidth, List<KeyValuePair<OcrLanguage, OcrEngine>> engines,
                KeyValuePair<OcrLanguage, OcrEngine>? engine, int hint, CancellationToken ct, int? turns = null, int pages = 1)
            {
                var drawn = new DrawnPage();
                try { drawn.Picture = await _ocr.RenderPageAsync(_path, page, ct, pixelWidth).ConfigureAwait(false); }
                catch (DrawingUnavailableException)
                {
                    drawn.Picture = Draw(index, _ocr.RenderWidth(page, pixelWidth), ct);
                    if (drawn.Picture == null) throw;
                    drawn.Redrawn = true;
                }
                try
                {
                    drawn.Read = await ReadUprightAsync(drawn.Picture, engines, engine, hint, ct, turns, pages).ConfigureAwait(false);
                    if (!drawn.Empty || drawn.Redrawn) return drawn;

                    var other = Draw(index, drawn.Picture.Width, ct);
                    if (other == null) return drawn;
                    var keep = false;
                    try
                    {
                        if (!LooksDifferent(drawn.Picture, other)) return drawn; // a photo or a blank page: both drew the same
                        var read = await ReadUprightAsync(other, engines, engine, hint, ct, turns, pages).ConfigureAwait(false);
                        if (Words(read) < FewWords || Words(read) <= Words(drawn.Read) * 2) return drawn;
                        keep = true;
                        drawn.Picture.Dispose();
                        drawn.Picture = other;
                        drawn.Read = read;
                        drawn.Redrawn = true;
                        return drawn;
                    }
                    finally { if (!keep) other.Dispose(); }
                }
                catch { drawn.Dispose(); throw; }
            }

            /// <summary>LaminaPDF's drawing; null when there is none.</summary>
            public Bitmap Draw(int index, int width, CancellationToken ct)
            {
                LaminaPdf.RenderedImage image;
                lock (_drawing)
                {
                    if (!_opened) { _opened = true; _other = LaminaPages.Open(_path, ct); }
                    image = _other?.Draw(index, width, ct);
                }
                if (image == null) return null;
                var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb);
                var data = bitmap.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    var row = new byte[Math.Abs(data.Stride)];
                    for (var y = 0; y < image.Height; y++)
                    {
                        var o = y * image.Width * 4;
                        for (var x = 0; x < image.Width; x++) { row[x * 3] = image.Rgba[o + x * 4 + 2]; row[x * 3 + 1] = image.Rgba[o + x * 4 + 1]; row[x * 3 + 2] = image.Rgba[o + x * 4]; } // GDI+ stores B, G, R
                        System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, image.Width * 3);
                    }
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }

            public void Dispose() => _other?.Dispose();
        }

        /// <summary>One of the drawings has something the other lacks: more than 1 % of the dots of two small copies differ clearly.</summary>
        static bool LooksDifferent(Bitmap a, Bitmap b)
        {
            using (var small = Prepare(a, 0, 400))
            using (var fitted = new Bitmap(b, small.Width, small.Height))
            {
                byte[] x = ToRgb(small), y = ToRgb(fitted);
                var different = 0;
                for (var i = 0; i < x.Length; i += 3) if (Math.Abs(x[i] + x[i + 1] + x[i + 2] - y[i] - y[i + 1] - y[i + 2]) > 90) different++;
                return different > x.Length / 3 / 100;
            }
        }

        /// <summary>Reads some pages again and puts our text beside the one the PDF has, without changing anything.</summary>
        public async Task<List<PdfPageTexts>> ComparePagesAsync(string path, int wanted, IProgress<string> progress, CancellationToken ct)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var engines = Engines();
                if (engines.Count == 0) throw NoEngine(null);
                var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
                var viewer = await WPdf.PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
                var result = PdfTextComparison.PickPages((int)viewer.PageCount, wanted).Select(p => new PdfPageTexts { Page = p }).ToList();
                PdfPageText.Read(path, result.Select(p => p.Page).ToList(), (i, text, scanned) => { result[i].Current = text; result[i].Scanned = scanned; }, ct);

                KeyValuePair<OcrLanguage, OcrEngine>? engine = null;
                var hint = 0;
                using (var pages = new PageReader(this, path))
                    foreach (var page in result)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report("Leyendo la página " + page.Page + " de «" + Path.GetFileName(path) + "»…");
                        using (var wpage = viewer.GetPage((uint)page.Page - 1))
                        using (var drawn = await pages.ReadAsync(wpage, page.Page - 1, 0, engines, engine, hint, ct).ConfigureAwait(false))
                        {
                            if (drawn.Read.Confident.HasValue) { engine = drawn.Read.Confident; hint = drawn.Read.Rotation; }
                            page.Ours = drawn.Read.Read.Result == null ? "" : string.Join(Environment.NewLine, drawn.Read.Read.Result.Lines.Select(l => l.Text));
                            using (var small = Prepare(drawn.Picture, drawn.Read.Rotation, 1600)) page.Picture = EncodeJpeg(small, 80);
                        }
                    }
                return result;
            }
            finally { _one.Release(); }
        }
    }
}
