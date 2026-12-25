using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core;
using Scrinium.Drawing;
using PdfSharp.Drawing;
using Scrinium.Search.Scan;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;
using Sharp = PdfSharp.Pdf;
using SharpIO = PdfSharp.Pdf.IO;
using WPdf = Windows.Data.Pdf;

namespace Scrinium.Ocr
{
    /// <summary>
    /// Searchable PDF from a scanned PDF or an image: every page keeps its look and gets an invisible text layer placed word by word
    /// from the boxes the Windows OCR engine returns, so the text can be found, selected and copied in any PDF viewer.
    /// </summary>
    internal sealed partial class OcrService
    {
        /// <param name="source">A scanned PDF (its pages stay as they are) or an image (it becomes a one-page PDF).</param>
        /// <param name="target">New file; the source is never modified.</param>
        /// <param name="language">Two-letter key of a language chosen by hand; null = the active ones, told apart by the first page.</param>
        /// <param name="thickness">Text weight of a scanned PDF, with <paramref name="background"/>; null = the ones of the settings.</param>
        public async Task<OcrOutcome> MakeSearchablePdfAsync(string source, string target, IProgress<string> progress, CancellationToken ct, string language = null, int? thickness = null, int? background = null)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var engines = Engines(language);
                if (engines.Count == 0) throw NoEngine(language);

                var name = Path.GetFileName(source);
                var started = System.Diagnostics.Stopwatch.StartNew();
                var done = await SearchableAsync(source, target, name, progress, language, thickness, background, ct).ConfigureAwait(false);
                _recognised?.Invoke(source, done.Text);
                OcrLog.Info("OCR a PDF «" + name + "»: " + done.Pages + " página(s), idioma " + done.Language + " → " + target + " (" + started.Elapsed.TotalSeconds.ToString("0.0") + " s)");
                return done;
            }
            finally { _one.Release(); }
        }

        async Task<OcrOutcome> SearchableAsync(string source, string target, string name, IProgress<string> progress, string language, int? thickness, int? background, CancellationToken ct)
        {
            using (var process = await OcrProcess.OpenAsync(PageEngine, new[] { source }, _settings(), ct, wholeDocument: true).ConfigureAwait(false))
            {
                Choose(process.Project.Document, language, thickness, background);
                if (!IsPdf(source)) process.Project.Document.Layers = false; // one image may well be a photo: it goes in as it is
                var steps = new Steps(step => progress?.Report("OCR a PDF «" + name + "»: página " + (step.Page + 1) + " de " + step.Total));
                var written = await process.WriteAsync(target, steps, ct).ConfigureAwait(false);
                return new OcrOutcome { Text = written.Text, Language = written.Language, Pages = written.Pages, NotCompressed = written.NotCompressed ?? "" };
            }
        }

        static void Choose(OcrPageSettings document, string language, int? thickness, int? background)
        {
            document.Language = language;
            document.Thickness = thickness ?? document.Thickness;
            document.Background = background ?? document.Background;
        }

        /// <summary>Hands each step over at once; Progress would do it later and in any order.</summary>
        sealed class Steps : IProgress<PageStep>
        {
            readonly Action<PageStep> _report;
            public Steps(Action<PageStep> report) { _report = report; }
            public void Report(PageStep step) => _report(step);
        }

        /// <summary>The page as it is displayed (turned by its /Rotate), at the width the OCR reads, as a picture that can be turned to find its orientation.</summary>
        /// <param name="pixelWidth">Width to render at instead of the OCR's (a scan rebuilt as MRC keeps its own resolution); 0 = the OCR's.</param>
        async Task<System.Drawing.Bitmap> RenderPageAsync(string path, WPdf.PdfPage page, CancellationToken ct, int pixelWidth = 0)
        {
            var bytes = await WindowsPdf.DrawAsync(new PageDrawing(path, (int)page.Index) { Width = RenderWidth(page, pixelWidth) }, ct).ConfigureAwait(false);
            using (var memory = new MemoryStream(bytes))
            using (var decoded = new System.Drawing.Bitmap(memory))
                return new System.Drawing.Bitmap(decoded); // a Bitmap keeps reading its stream; the copy does not need it
        }

        /// <param name="pixelWidth">The width wanted; 0 = the OCR's.</param>
        int RenderWidth(WPdf.PdfPage page, int pixelWidth)
        {
            var width = pixelWidth > 0 ? (uint)pixelWidth : (uint)Math.Min(_settings().RenderWidth, OcrEngine.MaxImageDimension - 1);
            if (page.Size.Height * width / page.Size.Width > OcrEngine.MaxImageDimension - 1) width = (uint)((OcrEngine.MaxImageDimension - 1) / page.Size.Height * page.Size.Width);
            return (int)width;
        }

        static void TryDelete(string file)
        {
            try { if (file != null && File.Exists(file)) File.Delete(file); } catch (IOException) { }
        }
    }
}
