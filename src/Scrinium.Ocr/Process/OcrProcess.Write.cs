using System.Runtime.ExceptionServices;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Scan;
using PdfPages = Scrinium.Search.PdfPages;

namespace Scrinium.Ocr;

internal sealed partial class OcrProcess
{
    /// <summary>Writes the new PDF, reading what is left to read. The files it is made from are never changed.</summary>
    /// <param name="target">It appears finished, or not at all.</param>
    public Task<WrittenPdf> WriteAsync(string target, IProgress<PageStep> progress, CancellationToken ct) => OneAtATime(async () =>
    {
        if (Path.GetFullPath(target) is var full && Project.Pages.Any(p => string.Equals(Path.GetFullPath(Project.IsPdf ? Project.File : (p.Half?.Whole ?? p).File), full, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("el PDF nuevo no puede sustituir a un fichero del que se hace");
        var staging = WorkFile.NewPath(".pdf"); // never beside the target, which may be on view and synchronised
        try
        {
            await KnowTheUsualAsync(progress, ct).ConfigureAwait(false);
            var written = Project.IsPdf ? await FromPdfAsync(staging, progress, ct).ConfigureAwait(false) : await FromImagesAsync(staging, progress, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            PdfLabels.Write(staging, Project, written.Order);
            WorkFile.Publish(staging, target);
            return written;
        }
        finally { Project.KeepUsual(false); TryDelete(staging); }
    }, ct);

    /// <summary>
    /// The pages that are evened share the colour of the paper of the document, and those made alike its size, so that has to be known before the first one is written: else they would change as they are read.
    /// Some pages all along it are enough.
    /// </summary>
    async Task KnowTheUsualAsync(IProgress<PageStep> progress, CancellationToken ct)
    {
        const int Enough = 15;
        var pages = Enumerable.Range(0, Project.Pages.Count).Where(i => Project.SettingsOf(i) is var s && (s.Paper == PaperLight.Even || s.Margins == 2) && s.Skip != true && s.Layers != false).ToList();
        for (var k = 0; k < Enough && pages.Count > 0; k++)
        {
            var page = pages[(int)((long)k * pages.Count / Enough)];
            if (!NeedsPreparing(page)) continue;
            ct.ThrowIfCancellationRequested();
            progress?.Report(new PageStep(page, Project.Pages.Count, Project.Pages[page].File));
            await TryReadAsync(page, ct).ConfigureAwait(false);
        }
        Project.KeepUsual(pages.Count > 0);
    }

    /// <summary>The text of all the pages and the language of the document, which is that of the last page that really read as one.</summary>
    sealed class Gathered
    {
        readonly StringBuilder _text = new();
        bool _any;
        public string Language = "";

        public void Add(PageReading reading)
        {
            if (reading == null) return;
            _text.AppendLine(reading.Text).AppendLine();
            if (_any && !reading.Confident) return;
            _any = true;
            Language = reading.LanguageName;
        }

        public string Text => _text.ToString().Trim();
    }

    // ---- From images ----

    async Task<WrittenPdf> FromImagesAsync(string staging, IProgress<PageStep> progress, CancellationToken ct)
    {
        var written = new WrittenPdf();
        var gathered = new Gathered();
        var layers = new ScanPdfWriter();
        var originals = new PdfDocument();
        var order = new List<bool>(); // of the pages written: whether each one is layers
        var pages = new List<int>();
        try
        {
            for (var i = 0; i < Project.Pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var about = Project.Pages[i];
                var settings = Project.SettingsOf(i);
                if (settings.Skip == true) continue;
                progress?.Report(new PageStep(i, Project.Pages.Count, about.File));
                try
                {
                    using var picture = (NeedsReading(i) ? await ReadPageAsync(i, 0, ct).ConfigureAwait(false) : null) ?? await DrawAsync(i, 0, ct).ConfigureAwait(false);
                    var (reading, turns) = AsWritten(i);
                    if (settings.Layers != false) Add(layers, Layers(i, picture, DpiOf(i, picture, true), turns, settings, reading));
                    else AddOriginal(originals, about.File, picture, DpiOf(i, picture, false), reading, turns);
                    order.Add(settings.Layers != false);
                    pages.Add(i);
                    if (turns != 0) written.Turned++;
                    gathered.Add(reading);
                    about.Problem = null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && IsOfThePage(ex))
                {
                    written.Unreadable++;
                    about.Problem = ex.Message;
                    OcrLog.Warn("OCR de la carpeta: «" + Path.GetFileName(about.File) + "» no se pudo usar: " + ex.Message);
                }
            }
            if (order.Count == 0) throw new InvalidOperationException(Project.Pages.Count == 1 && written.Unreadable > 0 ? Project.Pages[0].Problem : written.Unreadable > 0 ? "ninguna de las imágenes se pudo leer" : "no queda ninguna página");

            written.Layers = layers.PageCount;
            if (originals.PageCount == 0) layers.Save(staging);
            else if (written.Layers == 0) { originals.Save(staging); written.NotCompressed = "se ha elegido conservar las imágenes"; }
            else Interleave(layers, originals, order, staging);
        }
        finally { originals.Dispose(); }
        (written.Text, written.Language, written.Pages, written.Order) = (gathered.Text, gathered.Language, order.Count, pages);
        return written;
    }

    /// <summary>A page with the image as it is, and its text under it.</summary>
    void AddOriginal(PdfDocument document, string file, PagePicture picture, double dpi, PageReading reading, int turns)
    {
        using var image = Embeddable(file, picture);
        // 72 points per inch; without a usable resolution an A4 scan at 150 dpi is the usual case
        var points = 72.0 / (dpi >= 36 && dpi <= 1200 ? dpi : 150);
        double width = picture.Width * points, height = picture.Height * points;
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(width);
        page.Height = XUnit.FromPoint(height);
        using (var gfx = XGraphics.FromPdfPage(page))
        {
            if (reading?.PixelWidth > 0) HiddenText.Draw(gfx, reading.Words, (turns % 2 != 0 ? height : width) / reading.PixelWidth, 90 * turns, width, height);
            gfx.DrawImage(image, 0, 0, width, height);
        }
        page.Rotate = 90 * turns; // after drawing: PDFsharp takes the turn a page has at that moment
    }

    XImage Embeddable(string file, PagePicture picture)
    {
        if (picture.AsStored && Path.GetExtension(file).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png")
            try { return XImage.FromFile(file); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // a kind PDFsharp does not know (CMYK, 16 bits)
        var all = picture.Turned(0, int.MaxValue);
        var jpeg = _engine.Jpeg.EncodeJpeg(all.Rgb, all.Width, all.Height, false, 92);
        return XImage.FromStream(new MemoryStream(jpeg, 0, jpeg.Length, writable: false, publiclyVisible: true)); // PDFsharp takes its buffer
    }

    static void Interleave(ScanPdfWriter layers, PdfDocument originals, List<bool> order, string staging)
    {
        string first = staging + ".mrc", second = staging + ".orig";
        try
        {
            layers.Save(first);
            originals.Save(second);
            using var one = PdfReader.Open(first, PdfDocumentOpenMode.Import);
            using var other = PdfReader.Open(second, PdfDocumentOpenMode.Import);
            using var all = new PdfDocument();
            int a = 0, b = 0;
            foreach (var isLayers in order) all.AddPage(isLayers ? one.Pages[a++] : other.Pages[b++]);
            all.Save(staging);
        }
        finally { TryDelete(first); TryDelete(second); }
    }

    // ---- From a PDF ----

    /// <summary>
    /// Every page keeps its look and gets its text; those that are only a scanned picture are also rebuilt as layers, which take their place when the file gets
    /// clearly smaller, or without looking at that when they were asked for.
    /// </summary>
    async Task<WrittenPdf> FromPdfAsync(string staging, IProgress<PageStep> progress, CancellationToken ct)
    {
        var path = Project.Working;
        var name = Path.GetFileName(Project.File);
        var written = new WrittenPdf();
        var gathered = new Gathered();
        var withJoined = WithJoined(path, ct);
        using var joinedFile = new Leaving(withJoined == path ? null : withJoined);
        using var opened = new Opened(withJoined, PdfDocumentOpenMode.Modify);
        var document = opened.Document;
        var total = Math.Min(Project.Pages.Count, document.PageCount);
        if (MaxPages > 0 && MaxPages < total) total = MaxPages;

        var whyNot = ScannedPdf.WhyNotAScan(document);
        var isScan = whyNot == null;
        if (WholeDocument && isScan && total < document.PageCount) whyNot = "el límite de páginas del OCR deja páginas sin leer";
        var layers = !WholeDocument || whyNot == null ? new ScanPdfWriter() : null;
        var rebuilt = new List<int>();
        var asked = false;
        ExceptionDispatchInfo failed = null;
        var read = false;

        for (var i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            var about = Project.Pages[i];
            var settings = Project.SettingsOf(i);
            if (settings.Skip == true) continue;
            progress?.Report(new PageStep(i, total, path));
            var page = document.Pages[i];
            var scanned = WholeDocument ? isScan : about.Joined != null ? about.WhyNotLayers == null : ScannedPdf.WhyNotAScan(page) == null;
            if (WholeDocument) about.VisibleLetters = isScan ? 0 : ScannedPdf.VisibleLetters(page); // else it is known since it was opened
            var wanted = layers != null && scanned && settings.Layers != false;
            var (width, dpi) = wanted ? ResolutionOf(i, page) : (0, 0);

            PagePicture picture = null;
            try
            {
                if (NeedsReading(i))
                    try { picture = await ReadPageAsync(i, width, ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException && IsOfThePage(ex))
                    {
                        OcrLog.Warn("OCR a PDF «" + name + "»: la página " + (i + 1) + " no se pudo leer: " + ex.Message);
                        failed ??= ExceptionDispatchInfo.Capture(ex);
                        NoLayers(i, "la página " + (i + 1) + " no se pudo leer: " + ex.Message);
                        about.Problem = ex.Message;
                        wanted = false;
                    }
                var (reading, turns) = AsWritten(i);

                // One asked for by hand is made all the same: whoever asks has seen it
                if (wanted && settings.Layers != true && DrawnBadly(reading, page))
                {
                    OcrLog.Info("OCR a PDF «" + name + "»: " + _engine.Name + " no dibuja bien la página " + (i + 1) + "; " + Kept);
                    NoLayers(i, _engine.Name + " no dibuja bien la página " + (i + 1));
                    wanted = false;
                }
                if (wanted)
                    try
                    {
                        picture ??= await DrawAsync(i, width, ct).ConfigureAwait(false);
                        Add(layers, Layers(i, picture, dpi, turns, settings, reading));
                        rebuilt.Add(i);
                        asked |= settings.Layers == true || settings.Paper > 0 || settings.Margins > 0 || settings.Crop != null || settings.Angle != null; // another look is wanted, not another size
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && IsOfThePage(ex))
                    {
                        OcrLog.Warn("OCR a PDF «" + name + "»: la página " + (i + 1) + " no se pudo recomprimir (" + ex.Message + "); " + Kept);
                        NoLayers(i, "la página " + (i + 1) + " no se pudo recomprimir");
                    }

                if (turns != 0) written.Turned++;
                gathered.Add(reading);
                read |= reading != null;
                AddText(page, about.HasItsText ? null : reading, turns, scanned || ScannedPdf.ShowsOnlyPictures(page));
                written.Pages++;
            }
            finally { picture?.Dispose(); }
        }
        if (written.Pages == 0) throw new InvalidOperationException("no queda ninguna página");
        if (WholeDocument && !read) failed?.Throw(); // it is not a page, it is the reading that does not work

        for (var i = total - 1; i >= 0; i--)
            if (Project.SettingsOf(i).Skip == true) document.Pages.RemoveAt(i);
        var place = new Dictionary<int, int>(); // where each page is once those left out are gone
        for (int i = 0, at = 0; i < total; i++) if (Project.SettingsOf(i).Skip != true) place[i] = at++;
        written.Order = place.Keys.Order().ToList();

        PdfPages.DropOddInfoEntries(document); // a /Title that is not text would make the save fail
        var pages = document.PageCount;
        document.Save(staging);
        if (written.Turned > 0) OcrLog.Info("OCR a PDF «" + name + "»: " + written.Turned + " página(s) estaban de lado o boca abajo; se han girado");

        if (layers != null && rebuilt.Count > 0)
        {
            // Pages that are the whole document are written by our own writer, smaller; the others go into the document, that keeps the rest of what it has
            var alone = isScan && rebuilt.Count == pages;
            whyNot = KeepSmaller(staging, name, asked, file =>
            {
                if (alone) layers.Save(file);
                else PutLayers(staging, layers, rebuilt.ConvertAll(i => place[i]), file);
            });
            if (whyNot == null) written.Layers = rebuilt.Count;
        }
        else
        {
            whyNot ??= "se ha elegido conservar las páginas originales";
            OcrLog.Info("OCR a PDF «" + name + "»: sin comprimir: " + whyNot);
        }
        (written.Text, written.Language, written.NotCompressed) = (gathered.Text, gathered.Language, whyNot);
        return written;

        void NoLayers(int page, string reason)
        {
            whyNot = reason;
            if (!WholeDocument) return;
            layers = null;
            rebuilt.Clear();
        }
    }

    /// <summary>A file that goes when the work ends.</summary>
    sealed class Leaving(string file) : IDisposable { public void Dispose() => TryDelete(file); }

    string Kept => WholeDocument ? "se conservan las páginas originales, sin recomprimir" : "se conserva la original";

    /// <param name="scanned">It is only pictures, so any text in it is that of an earlier OCR.</param>
    static void AddText(PdfPage page, PageReading reading, int turns, bool scanned)
    {
        if (reading != null && (scanned || reading.Words?.Count > 0)) ScannedPdf.RemoveHiddenText(page, scanned); // the new one takes its place
        // The page was drawn as it is displayed, that is already turned by its /Rotate. If it only read upright turned further, that turn is added to its
        // /Rotate, so the new PDF shows it the right way up; the text goes into the page as it is stored
        var rotate = (((page.Rotate + 90 * turns) % 360) + 360) % 360;
        if (turns != 0) page.Rotate = rotate;
        if (reading == null || reading.PixelWidth <= 0) return;
        // Stored size from the MediaBox: PdfPage.Width/Height may already report the turned page
        var seen = PdfNewLayer.SeenBox(page);
        double width = seen.Width, height = seen.Height;
        using var gfx = XGraphics.FromPdfPage(page, HiddenText.DebugVisible ? XGraphicsPdfPageOptions.Append : XGraphicsPdfPageOptions.Prepend); // under the scanned picture, as OCR software does
        HiddenText.Draw(gfx, reading.Words, (rotate == 90 || rotate == 270 ? height : width) / reading.PixelWidth, rotate, width, height, seen.X1, seen.Y2);
    }

    /// <summary>The copy with layers replaces the one with the original pages only when it is clearly smaller (a scan already well compressed can grow), or when it was asked for.</summary>
    /// <returns>Why the original pages stay; null when the rebuilt ones took their place.</returns>
    static string KeepSmaller(string staging, string name, bool asked, Action<string> write)
    {
        var rebuilt = staging + ".mrc";
        try
        {
            write(rebuilt);
            long kept = new FileInfo(staging).Length, small = new FileInfo(rebuilt).Length;
            if (asked || small < kept * 0.9)
            {
                File.Delete(staging);
                File.Move(rebuilt, staging);
                OcrLog.Info("OCR a PDF «" + name + "»: páginas escaneadas recomprimidas (MRC), " + Kb(kept) + " → " + Kb(small));
                return null;
            }
            OcrLog.Info("OCR a PDF «" + name + "»: recomprimir no ahorraba (" + Kb(kept) + " → " + Kb(small) + "); se conservan las páginas originales");
            return "comprimir no ahorraba";
        }
        catch (IOException ex) { OcrLog.Warn("OCR a PDF «" + name + "»: no se pudo guardar la versión recomprimida: " + ex.Message); return "no se pudo guardar la versión comprimida"; }
        finally { TryDelete(rebuilt); }
    }

    static string Kb(long bytes) => (bytes / 1024).ToString("N0") + " KB";

    /// <summary>Changes what some pages draw, and not the pages themselves: bookmarks and links still lead to them.</summary>
    /// <param name="places">Of each page of <paramref name="layers"/>, from 0.</param>
    static void PutLayers(string kept, ScanPdfWriter layers, List<int> places, string target)
    {
        var alone = target + ".pages";
        try
        {
            layers.Save(alone);
            using var from = PdfReader.Open(alone, PdfDocumentOpenMode.Import);
            using var document = PdfReader.Open(kept, PdfDocumentOpenMode.Modify);
            for (var i = 0; i < places.Count; i++)
            {
                var page = document.Pages[places[i]];
                var guest = document.AddPage(from.Pages[i]);
                foreach (var key in new[] { "/CropBox", "/BleedBox", "/TrimBox", "/ArtBox", "/Rotate", "/UserUnit", "/Group", "/Thumb" }) page.Elements.Remove(key);
                // Written although it is 0: it may come from the parent
                page.Elements.SetInteger("/Rotate", 0);
                foreach (var key in new[] { "/MediaBox", "/Resources", "/Contents" }) page.Elements[key] = guest.Elements[key];
                document.Pages.Remove(guest);
            }
            document.Save(target);
        }
        finally { TryDelete(alone); }
    }
}
