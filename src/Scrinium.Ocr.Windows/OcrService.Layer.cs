using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PdfSharp.Drawing;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Windows.Media.Ocr;
using Windows.Storage;
using Sharp = PdfSharp.Pdf;
using SharpIO = PdfSharp.Pdf.IO;
using WPdf = Windows.Data.Pdf;

namespace Scrinium.Ocr
{
    internal sealed partial class OcrService
    {
        /// <summary>
        /// Writes a copy of a scanned PDF where the text of the pages that our OCR reads better is ours. The other pages, the pictures, the bookmarks and the notes
        /// stay. The copy is checked against the original; if anything is off, it is deleted and this throws.
        /// </summary>
        public async Task<NewTextLayer> MakeNewTextLayerAsync(string source, string target, IProgress<string> progress, CancellationToken ct)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var engines = Engines();
                if (engines.Count == 0) throw NoEngine(null);
                PdfNewLayer.EnsureCanChange(source);

                var hash = FileHash.Of(source);
                var done = false;
                try
                {
                    var result = await WriteLayerAsync(source, target, engines, progress, ct).ConfigureAwait(false);
                    result.SourceHash = hash;
                    done = true;
                    return result;
                }
                finally { if (!done) TryDelete(target); }
            }
            finally { _one.Release(); }
        }

        async Task<NewTextLayer> WriteLayerAsync(string source, string target, List<KeyValuePair<OcrLanguage, OcrEngine>> engines, IProgress<string> progress, CancellationToken ct)
        {
            var name = Path.GetFileName(source);
            progress?.Report("«" + name + "»: leyendo el texto que tiene…");
            var viewer = await OpenViewerAsync(source, ct).ConfigureAwait(false);
            var total = (int)viewer.PageCount;
            var pages = Enumerable.Range(1, total).Select(p => new PdfPageTexts { Page = p }).ToList();
            PdfPageText.Read(source, pages.Select(p => p.Page).ToList(), (i, text, scanned) => { pages[i].Current = text; pages[i].Scanned = scanned; }, ct);

            var changed = new HashSet<int>();
            var reasons = new HashSet<string>();
            Sharp.PdfDocument document;
            try { document = SharpIO.PdfReader.Open(source, SharpIO.PdfDocumentOpenMode.Modify); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { throw new InvalidOperationException("no se puede modificar (¿está dañado?): " + ex.Message); }
            string before;
            using (document)
            {
                if (document.PageCount != total) throw new InvalidOperationException("no se leen bien todas sus páginas");
                before = PdfNewLayer.Extras(document);
                KeyValuePair<OcrLanguage, OcrEngine>? engine = null;
                var hint = 0;
                using (var reader = new PageReader(this, source))
                    foreach (var page in pages)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report("«" + name + "»: página " + page.Page + " de " + total);
                        using (var wpage = viewer.GetPage((uint)page.Page - 1))
                        using (var drawn = await reader.ReadAsync(wpage, page.Page - 1, 0, engines, engine, hint, ct).ConfigureAwait(false))
                        {
                            var read = drawn.Read;
                            if (read.Confident.HasValue) { engine = read.Confident; hint = read.Rotation; }
                            if (read.Read.Result == null) continue;
                            page.Ours = string.Join(Environment.NewLine, read.Read.Result.Lines.Select(l => l.Text));
                            if (!PdfNewLayer.TakeOurs(page)) continue;

                            var stored = document.Pages[page.Page - 1];
                            if (PdfNewLayer.RemoveOld(stored, page.Current) is string reason) { reasons.Add(reason); continue; }

                            // The page is not turned, unlike in «OCR a PDF»: only its text changes. The words go as they are read
                            var rotate = (((stored.Rotate + 90 * read.Rotation) % 360) + 360) % 360;
                            var seen = PdfNewLayer.SeenBox(stored);
                            double width = seen.Width, height = seen.Height;
                            using (var gfx = XGraphics.FromPdfPage(stored, XGraphicsPdfPageOptions.Prepend))
                                HiddenText.Draw(gfx, Words(read.Read.Result), (rotate == 90 || rotate == 270 ? height : width) / read.Read.PixelWidth, rotate, width, height, seen.X1, seen.Y2);
                            changed.Add(page.Page);
                        }
                    }
                if (changed.Count == 0)
                    throw new InvalidOperationException(PdfNewLayer.NothingChanged(reasons));
                PdfPages.DropOddInfoEntries(document);
                document.Save(target);
            }

            progress?.Report("«" + name + "»: comprobando el PDF nuevo…");
            await CheckLayerAsync(source, target, pages, changed, before, viewer, ct).ConfigureAwait(false);
            return NewTextLayer.Of(pages, changed);
        }

        static async Task<WPdf.PdfDocument> OpenViewerAsync(string path, CancellationToken ct)
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            return await WPdf.PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
        }

        async Task CheckLayerAsync(string source, string target, List<PdfPageTexts> pages, HashSet<int> changed, string before, WPdf.PdfDocument old, CancellationToken ct)
        {
            PdfNewLayer.CheckContents(target, pages, changed, before, ct);
            var fresh = await OpenViewerAsync(target, ct).ConfigureAwait(false);
            foreach (var page in changed)
            {
                ct.ThrowIfCancellationRequested();
                using (var a = old.GetPage((uint)page - 1))
                using (var b = fresh.GetPage((uint)page - 1))
                using (var was = await RenderPageAsync(source, a, ct, 700).ConfigureAwait(false))
                using (var now = await RenderPageAsync(target, b, ct, 700).ConfigureAwait(false))
                {
                    var different = was.Size == now.Size ? Different(was, now) : 1;
                    if (different <= PdfNewLayer.SameLook) continue;
                    OcrLog.Info("Capa de texto: página " + page + " de " + source + ": " + was.Size + " y " + now.Size + ", distinta en un " + (different * 100).ToString("0.000") + " %");
                    throw new InvalidOperationException("la página " + page + " no se veía igual");
                }
            }
        }

        internal static double Different(Bitmap a, Bitmap b) => PdfNewLayer.Different(ToRgb(a), ToRgb(b), a.Width, a.Height);
    }
}
