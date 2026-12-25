using System.Runtime.InteropServices;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Scan;
using PdfPages = Scrinium.Search.PdfPages;

namespace Scrinium.Ocr;

/// <summary>A page about to be worked on.</summary>
/// <param name="Page">From 0.</param>
internal readonly record struct PageStep(int Page, int Total, string File);

internal sealed class PagePreview
{
    /// <summary>The page as it will be in the new PDF.</summary>
    public ScanImage Picture { get; init; }
    public bool Layers { get; init; }

    /// <summary>What a page of layers takes in the file; 0 = an original page.</summary>
    public long Bytes { get; init; }

    /// <summary>What it takes now: the image file, or what the page of the PDF draws; 0 = not known.</summary>
    public long OriginalBytes { get; init; }

    /// <summary>Per cent of the original size that is saved; negative when it grows, null when it is not known.</summary>
    public int? Saved => !Layers || OriginalBytes <= 0 ? null : (int)Math.Min(99, Math.Round(100 - 100.0 * Bytes / OriginalBytes));
    public PageKind? Kind { get; init; }

    /// <summary>Degrees clockwise it was turned to be straight.</summary>
    public double Angle { get; init; }

    /// <summary>Why it stays as it is although nobody asked for that, for the user; null when there is nothing to tell.</summary>
    public string WhyNotLayers { get; init; }
}

internal sealed class WrittenPdf
{
    public string Text = "";
    public string Language = "";
    public int Pages;

    /// <summary>The place in the project of each page of the PDF.</summary>
    public List<int> Order = new();

    /// <summary>Pages rebuilt as layers.</summary>
    public int Layers;

    /// <summary>Pages that were sideways or upside down.</summary>
    public int Turned;

    /// <summary>Images left out because they could not be read.</summary>
    public int Unreadable;

    /// <summary>Why no page was rebuilt as layers; null when some were.</summary>
    public string NotCompressed;
}

/// <summary>
/// A searchable PDF, step by step: open, read the pages, look at how they will be, change settings and write. No step needs the one before: what is
/// missing is done then, and what was read is kept while it is good for the settings of the page. One step runs at a time.
/// Scrinium does it all at once with <see cref="WriteAsync"/> and <see cref="WholeDocument"/>.
/// </summary>
internal sealed partial class OcrProcess : IDisposable
{
    /// <summary>Longest side of a page rebuilt as layers.</summary>
    public const int MaxImageSide = 4000;

    /// <summary>Fewer words than this and a page may have been drawn without its letters.</summary>
    const int FewWords = 10;

    readonly IPageEngine _engine;
    IReadOnlyList<string> _languages;
    IPageSource _pdf;
    readonly SemaphoreSlim _one = new(1, 1);
    string _likelyLanguage;
    int _likelyTurns;

    // The page being looked at, so that changing its settings does not draw it again
    int _keptPage = -1, _keptWidth;
    PagePicture _kept;

    public OcrProject Project { get; }

    /// <summary>All the pages of a PDF are rebuilt as layers or none is, and none when the document would lose something (bookmarks, a form).</summary>
    public bool WholeDocument { get; init; }

    /// <summary>Pages of a PDF that are read; 0 = all.</summary>
    public int MaxPages { get; init; }

    OcrProcess(IPageEngine engine, IReadOnlyList<string> languages, IPageSource pdf, OcrProject project, int maxPages, bool whole)
    {
        _engine = engine; _languages = languages; _pdf = pdf; Project = project; MaxPages = maxPages; WholeDocument = whole;
    }

    /// <summary>What the system says of a PDF it cannot open is often only a number.</summary>
    static string WhyNotOpened(string path, string system, Exception ex)
    {
        try
        {
            var info = PdfPages.Inspect(path);
            return info.NeedsPassword || info.IsEncrypted || SaysEncrypted(path) ? "está protegido con contraseña; quítasela antes" : system + " no puede abrirlo (" + ex.Message + ")";
        }
        catch (PdfPagesException bad) when (bad.Problem == PdfPagesProblem.Unreadable) { return "está dañado o no es un PDF"; }
        catch (Exception other) when (other is not OutOfMemoryException) { return ex.Message; }
    }

    /// <summary>PDFsharp opens some protected files as if they were not. The trailer, never compressed, is at the end, or at the start of one made for the web.</summary>
    static bool SaysEncrypted(string path)
    {
        const int Ends = 65536;
        using var file = File.OpenRead(path);
        var bytes = new byte[Ends];
        bool Has() => bytes.AsSpan(0, file.ReadAtLeast(bytes, Ends, throwOnEndOfStream: false)).IndexOf("/Encrypt"u8) >= 0;
        if (Has()) return true;
        file.Position = Math.Max(0, file.Length - Ends);
        return Has();
    }

    /// <param name="files">One PDF, or the images in the order of their pages.</param>
    public static async Task<OcrProcess> OpenAsync(IPageEngine engine, IReadOnlyList<string> files, OcrSettings settings, CancellationToken ct, bool wholeDocument = false, bool checkWords = false)
    {
        if (files.Count == 0) throw new ArgumentException("no hay ningún fichero");
        var isPdf = IsPdf(files[0]);
        if (files.Count > 1 && files.Any(IsPdf)) throw new NotSupportedException("se abre un PDF, o varias imágenes, pero no las dos cosas a la vez");
        var document = OcrPageSettings.From(settings);
        if (!isPdf)
            return new OcrProcess(engine, settings.ActiveKeys(), null, new OcrProject(false, files.Select(f => new OcrProjectPage { File = f }).ToList(), document), 0, wholeDocument) { ChecksWords = checkWords };

        IPageSource pdf;
        try { pdf = await engine.OpenAsync(files[0], ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not FileNotFoundException) { throw new InvalidOperationException(WhyNotOpened(files[0], engine.Name, ex), ex); }
        try
        {
            var pages = Enumerable.Range(0, pdf.PageCount).Select(i => new OcrProjectPage { File = files[0], Index = i }).ToList();
            var project = new OcrProject(true, pages, document);
            if (!wholeDocument) // when all is done at once it is seen at that moment, in the document being changed
                using (var opened = new Opened(files[0], PdfDocumentOpenMode.Import))
                {
                    (project.Title, project.Author, project.Bookmarks) = PdfLabels.Read(opened.Document);
                    for (var i = 0; i < pages.Count; i++)
                    {
                        pages[i].WhyNotLayers = i < opened.Document.PageCount ? ScannedPdf.WhyNotAScan(opened.Document.Pages[i]) : "no se puede abrir";
                        if (pages[i].WhyNotLayers != null && i < opened.Document.PageCount) pages[i].VisibleLetters = ScannedPdf.VisibleLetters(opened.Document.Pages[i]);
                    }
                }
            return new OcrProcess(engine, settings.ActiveKeys(), pdf, project, settings.MaxPages, wholeDocument) { ChecksWords = checkWords };
        }
        catch { pdf.Dispose(); throw; }
    }

    static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public void Dispose() { _kept?.Dispose(); _kept = null; foreach (var page in Project.Pages) page.Joined?.Dispose(); _pdf?.Dispose(); DeleteHalves(); }

    /// <summary>Closes it once the step in course ends.</summary>
    public Task CloseAsync() => OneAtATime(() => { Dispose(); return Task.FromResult(true); }, CancellationToken.None);

    async Task<T> OneAtATime<T>(Func<Task<T>> step, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try { return await step().ConfigureAwait(false); }
        finally { _one.Release(); }
    }

    // ---- Reading ----

    /// <summary>The languages tried on the pages that have none chosen. Those already read among others have to be read again.</summary>
    public IReadOnlyList<string> Languages
    {
        get => _languages;
        set
        {
            if (value.Count == 0) throw new ArgumentException("no hay ningún idioma");
            if (value.ToHashSet().SetEquals(_languages)) return;
            _languages = value.ToList();
            _likelyLanguage = null;
            foreach (var page in Project.Pages.Concat(Project.Pages.SelectMany(p => p.Joined?.Parts ?? Array.Empty<OcrProjectPage>()))) if (string.IsNullOrEmpty(page.Reading?.AskedLanguage) && page.Reading?.Corrected is not > 0) page.Reading = null;
        }
    }

    /// <summary>It has not been read, or it was with a language or a turn that are no longer the ones chosen.</summary>
    public bool NeedsReading(int page)
    {
        var settings = Project.SettingsOf(page);
        if (settings.Recognise == false) return false;
        var reading = Project.Pages[page].Reading;
        // One with words put right by hand is not lost for choosing a language for the whole document
        var otherLanguage = reading != null && (reading.AskedLanguage ?? "") != (settings.Language ?? "") && (reading.Corrected == 0 || Project.Pages[page].Own.Language != null);
        return reading == null || otherLanguage || WantsOtherText(page) || (settings.Turns == null ? reading.AskedTurns != null : reading.Turns != Quarter(settings.Turns.Value));
    }

    /// <summary>What it has read is not of where its text is wanted from: an earlier OCR, or reading it now.</summary>
    bool WantsOtherText(int page) => Project.Pages[page].Reading is { } reading && (KeepsText(page) ? !reading.FromBefore && !reading.NothingBefore : reading.FromBefore)
        && (reading.Corrected == 0 || Project.Pages[page].Own.KeepText != null); // as with the language, what was put right by hand is not lost for a choice for the whole document

    bool KeepsText(int page) => Project.IsPdf && !WholeDocument && Project.SettingsOf(page).KeepText == true && Project.Pages[page].Joined == null;

    /// <summary>
    /// Puts the text of the earlier OCR in the place of what was read. Its turn, its language and its type are still those found out by reading it now, that the
    /// earlier one does not say.
    /// </summary>
    async Task TakeTextFromBeforeAsync(int page, CancellationToken ct)
    {
        var about = Project.Pages[page];
        var read = about.Reading;
        List<ScanWord> words = null;
        List<int> starts = null;
        if (!about.HasItsText)
            try { words = await Task.Run(() => PdfPageWords.Read(about.File, about.Index, read.Turns, read.PixelWidth, about.VisibleLetters == 0, out starts), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { OcrLog.Warn("No se pudo leer el texto que ya tenía la página " + (page + 1) + "; se queda el reconocido ahora", ex); }
        if (words is not { Count: > 0 }) { read.NothingBefore = true; return; }
        about.Reading = new PageReading
        {
            Words = words, LineStarts = starts, WordCount = words.Count, FromBefore = true, PixelWidth = read.PixelWidth, Turns = read.Turns, Language = read.Language, LanguageName = read.LanguageName,
            Confident = read.Confident, Redrawn = read.Redrawn, AskedLanguage = read.AskedLanguage, AskedTurns = read.AskedTurns,
        };
        about.Reading.Text = PageWords.TextOf(about.Reading);
        about.Doubts = null;
    }

    /// <summary>It has to be read, or its type is not known: also that of a page whose text is not wanted takes reading it.</summary>
    public bool NeedsPreparing(int page) => Project.SettingsOf(page).Skip != true && (NeedsReading(page) || Project.Pages[page].Type == null);

    /// <summary>What was read of the page, null when that is not wanted, and the turn it is written with.</summary>
    (PageReading Reading, int Turns) AsWritten(int page)
    {
        var settings = Project.SettingsOf(page);
        var reading = settings.Recognise == false || NeedsReading(page) ? null : Project.Pages[page].Reading;
        if (settings.Turns is int chosen) return (reading, Quarter(chosen));
        return Project.GuessedTurns(page) is int guessed ? (reading?.WithoutText(), guessed) : (reading, reading?.Turns ?? Project.TurnsOf(page));
    }

    static int Quarter(int turns) => ((turns % 4) + 4) % 4;

    /// <summary>Reads the pages that need it.</summary>
    /// <param name="pages">From 0; null = all.</param>
    public Task ReadAsync(IEnumerable<int> pages, IProgress<PageStep> progress, CancellationToken ct) => OneAtATime(async () =>
    {
        foreach (var page in pages ?? Enumerable.Range(0, Project.Pages.Count))
        {
            ct.ThrowIfCancellationRequested();
            if (!NeedsReading(page) || Project.SettingsOf(page).Skip == true) continue;
            progress?.Report(new PageStep(page, Project.Pages.Count, Project.Pages[page].File));
            await TryReadAsync(page, ct).ConfigureAwait(false);
        }
        return true;
    }, ct);

    /// <summary>Reads a page and finds out what is in it (<see cref="OcrProjectPage.Type"/>), if any of that is missing.</summary>
    public Task PrepareAsync(int page, CancellationToken ct) => PrepareAsync(new[] { page }, ct);

    /// <summary>How many pages are worth handing over to <see cref="PrepareAsync(IReadOnlyCollection{int}, CancellationToken)"/>.</summary>
    public int AtOnce => Math.Max(1, _engine.AtOnce);

    /// <summary>
    /// As with one page, all of them at the same time. They start from what the pages before them were like, and what they were like is only taken
    /// into account when all have ended and in their order: so what is read does not depend on which one ends first.
    /// </summary>
    public Task PrepareAsync(IReadOnlyCollection<int> pages, CancellationToken ct) => OneAtATime(async () =>
    {
        var pending = pages.Distinct().Where(NeedsPreparing).ToList();
        foreach (var some in pending.Chunk(AtOnce))
        {
            ct.ThrowIfCancellationRequested();
            if (some.Length == 1) { await TryReadAsync(some[0], ct).ConfigureAwait(false); continue; }
            await Task.WhenAll(some.Select(page => Task.Run(() => TryReadAsync(page, ct, learn: false), ct))).ConfigureAwait(false);
            foreach (var page in some) if (Project.Pages[page].Problem == null) Learn(Project.Pages[page]);
        }
        return true;
    }, ct);

    /// <summary>The next pages are probably like this one.</summary>
    void Learn(OcrProjectPage page)
    {
        if (page is { Reading: { Confident: true } reading, Joined: null }) (_likelyLanguage, _likelyTurns) = (reading.Language, reading.Turns);
    }

    async Task TryReadAsync(int page, CancellationToken ct, bool learn = true)
    {
        try { using (await ReadPageAsync(page, 0, ct, learn).ConfigureAwait(false)) { } }
        catch (Exception ex) when (IsOfThePage(ex)) { Project.Pages[page].Problem = ex.Message; }
    }

    /// <summary>What a damaged page or image throws: it must not lose the others.</summary>
    static bool IsOfThePage(Exception ex) =>
        ex is ArgumentException or OutOfMemoryException or InvalidOperationException or IOException or ExternalException or NotSupportedException or UnauthorizedAccessException or DrawingUnavailableException;

    /// <returns>The picture it was read in, for the one who wants to go on with it; it may be null (<see cref="ReadPage.Picture"/>).</returns>
    async Task<PagePicture> ReadPageAsync(int page, int width, CancellationToken ct, bool learn = true)
    {
        var picture = await ReadOnceAsync(page, width, learn, ct).ConfigureAwait(false);
        // Only now is its type known, and those of that type may have to be read in another way
        for (var again = 0; again < 2 && NeedsReading(page); again++)
        {
            picture?.Dispose();
            picture = await ReadOnceAsync(page, width, learn, ct).ConfigureAwait(false);
        }
        return picture;
    }

    async Task<PagePicture> ReadOnceAsync(int page, int width, bool learn, CancellationToken ct)
    {
        var about = Project.Pages[page];
        var settings = Project.SettingsOf(page);
        if (KeepsText(page) && WantsOtherText(page) && about.FoundType != null)
        {
            // It was already read, which takes much longer than this
            await TakeTextFromBeforeAsync(page, ct).ConfigureAwait(false);
            if (!NeedsReading(page)) return null;
        }
        var request = new ReadRequest
        {
            Languages = string.IsNullOrEmpty(settings.Language) ? _languages : new[] { settings.Language }, Turns = settings.Turns is int turns ? Quarter(turns) : null,
            LikelyLanguage = _likelyLanguage, LikelyTurns = _likelyTurns,
            Pages = about.Joined?.Parts.Count ?? 1, Across = about.Joined is { Layout.Stacked: false } row ? row.Parts.Count : 1,
        };
        if (width <= 0 && about.Joined is { Source: { } alone } joined) width = Math.Max(1, (int)Math.Round(alone.WidthInches(0) * joined.DrawDpi)); // the usual width is that of one page
        var source = about.Joined?.Source ?? _pdf ?? await _engine.OpenAsync(about.File, ct).ConfigureAwait(false);
        try
        {
            var read = await source.ReadAsync(about.Index, width, request, ct).ConfigureAwait(false);
            read.Reading.AskedLanguage = settings.Language;
            read.Reading.AskedTurns = request.Turns;
            Check?.Mend(read.Reading);
            about.Reading = read.Reading;
            about.Doubts = null;
            about.Problem = null;
            if (request.Turns == null) about.FoundTurns = read.Reading.Turns;
            if (!WholeDocument && (about.FoundType == null || !Project.TypeSaysHowToRead(page))) await LookAtAsync(about, source, read, ct).ConfigureAwait(false);
            if (KeepsText(page)) await TakeTextFromBeforeAsync(page, ct).ConfigureAwait(false);
            if (learn) Learn(about);
            return read.Picture;
        }
        finally { if (_pdf == null) source.Dispose(); }
    }

    /// <summary>Its type and its size.</summary>
    static async Task LookAtAsync(OcrProjectPage about, IPageSource source, ReadPage read, CancellationToken ct)
    {
        PagePicture own = null;
        try
        {
            var picture = read.Picture ?? (own = await source.DrawAsync(about.Index, PageClassifier.Side, ct).ConfigureAwait(false));
            var inches = source.WidthInches(about.Index);
            var unit = inches > 0 ? inches / picture.Width : picture.Dpi >= 36 ? 1 / picture.Dpi : 1;
            (about.Width, about.Height) = (picture.Width * unit, picture.Height * unit);
            var seen = picture.Turned(read.Reading.Turns, PageClassifier.Side);
            (about.Shape, about.ShapeTurns) = (PageShape.Measure(picture.Turned(read.Reading.Turns, PageShape.Side)), read.Reading.Turns);
            about.PaperColour = PaperLight.Colour(seen.Rgb, seen.Width, seen.Height);
            about.FoundType = PageClassifier.Classify(seen, read.Reading.Words, read.Reading.PixelWidth);
            // The shades of a photographed page pass for a picture when there is nothing else on it
            if (about.FoundType == PageType.Picture && about.PaperColour != null)
            {
                var even = new ScanImage { Rgb = PaperLight.Apply(seen.Rgb, seen.Width, seen.Height, 0, PaperLight.Even), Width = seen.Width, Height = seen.Height };
                if (PageClassifier.Classify(even, read.Reading.Words, read.Reading.PixelWidth) == PageType.Blank) about.FoundType = PageType.Blank;
            }
        }
        catch (Exception ex) when (IsOfThePage(ex))
        {
            OcrLog.Warn("No se pudo ver de qué tipo es una página", ex);
            about.FoundType = PageType.Mixed; // it was read, and this one is right for any
        }
        finally { own?.Dispose(); }
    }

    async Task<PagePicture> DrawAsync(int page, int width, CancellationToken ct)
    {
        var about = Project.Pages[page];
        if ((about.Joined?.Source ?? _pdf) is { } pdf) return await pdf.DrawAsync(about.Index, width, ct).ConfigureAwait(false);
        using var source = await _engine.OpenAsync(about.File, ct).ConfigureAwait(false);
        return await source.DrawAsync(0, about.Joined == null ? 0 : MaxJoinedSide, ct).ConfigureAwait(false);
    }

    /// <summary>As <see cref="ScanResolution(PdfPage, double)"/>, for the page in that place.</summary>
    (int Width, double Dpi) ResolutionOf(int page, PdfPage drawn)
    {
        if (Project.Pages[page].Joined is not { } joined) return ScanResolution(drawn, _pdf.WidthInches(page), Project.Pages[page].Half);
        return (Math.Max(1, (int)Math.Round(joined.Source.WidthInches(0) * joined.DrawDpi)), joined.Dpi);
    }

    /// <summary>The resolution of the picture of an image: what it says, or what its pages said when it is several.</summary>
    double DpiOf(int page, PagePicture picture, bool layers) =>
        Project.Pages[page].Joined is { } joined ? (layers ? joined.Dpi : joined.OwnDpi) * picture.Width / joined.PixelWidth : picture.Dpi;

    /// <summary>
    /// How a scanned page is drawn to be rebuilt: pixels and the resolution that gives, 0 for a picture that claims a page as big as a poster, which is fitted on an A4 sheet.
    /// A page whose picture cannot be measured (it is inside a form) is drawn about as wide as the OCR reads, and keeps its size.
    /// </summary>
    static (int Width, double Dpi) ScanResolution(PdfPage page, double widthInches, PageHalf half = null)
    {
        if (widthInches <= 0) return (0, 0);
        double dpi = 0;
        var known = false;
        try { dpi = ScannedPdf.RenderDpi(page, MaxImageSide, out known, half?.WholeInches ?? 0); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        if (dpi <= 0)
        {
            var longest = Math.Max(widthInches, Math.Max(page.MediaBox.Width, page.MediaBox.Height) / 72);
            // Under 100 the builder would take it for a poster
            dpi = Math.Max(100, Math.Min(Math.Clamp(UnmeasuredWidth / widthInches, ScannedPdf.MinDpi, 600), MaxImageSide / longest));
            known = true;
        }
        return (Math.Max(1, (int)Math.Round(widthInches * dpi)), known ? dpi : 0);
    }

    const double UnmeasuredWidth = 2200;

    // ---- Layers ----

    /// <param name="dpi">Resolution of <paramref name="picture"/>; a missing or silly one (72 dpi, 0) makes the builder fit the page on an A4 sheet instead of a poster.</param>
    BuiltPage Layers(int page, PagePicture picture, double dpi, int turns, OcrPageSettings settings, PageReading reading)
    {
        double pixels = turns % 2 != 0 ? picture.Height : picture.Width;
        var upright = picture.Turned(turns, Project.Pages[page].Joined == null ? MaxImageSide : MaxJoinedSide);
        // The resolution is the scan's, reduced in step with the pixels when the picture was shrunk
        dpi = dpi >= 100 && dpi <= 1200 ? dpi * upright.Width / pixels : 0;
        var words = reading?.Words ?? new List<ScanWord>();
        double wordsWidth = reading?.PixelWidth ?? 0;
        var frame = FrameOf(page, upright, turns, settings);
        if (!frame.IsWhole(upright.Width, upright.Height))
        {
            if (wordsWidth > 0) words = frame.Move(words, upright.Width / wordsWidth, upright.Width, upright.Height);
            upright = frame.Apply(upright);
            wordsWidth = upright.Width;
        }
        var rgb = PaperLight.Apply(upright.Rgb, upright.Width, upright.Height, dpi, settings.Paper ?? 0, Project.PaperOf(page), settings.RemoveSpecks ?? true);
        var options = MrcOptions.From(settings.Thickness ?? 1, settings.Background ?? 1, settings.RemoveSpecks ?? true, settings.Blackness ?? 0);
        options.FaintStrokes = settings.Paper > 0; // with no shadows or stains left, what is faint is a thin stroke or a pencil
        return new BuiltPage(MrcBuilder.Build(rgb, upright.Width, upright.Height, dpi, options), words, wordsWidth, frame.Angle);
    }

    /// <summary>A page rebuilt as layers and the words that go in it, in dots of a picture of it <paramref name="WordsWidth"/> wide.</summary>
    readonly record struct BuiltPage(MrcPage Layers, List<ScanWord> Words, double WordsWidth, double Angle);

    static void Add(ScanPdfWriter writer, BuiltPage page) => writer.AddPage(page.Layers, page.Words, page.WordsWidth);

    /// <summary>What of the page is written, and how much it is turned to be straight.</summary>
    PageFrame FrameOf(int page, ScanImage upright, int turns, OcrPageSettings settings)
    {
        int w = upright.Width, h = upright.Height;
        if (settings.Straighten != true && settings.Angle is null or 0 && !(settings.Margins > 0) && settings.Crop == null) return new(0, new(0, 0, w, h), new(0, 0, w, h));
        var about = Project.Pages[page];
        var shape = ShapeOf(about, upright, turns, settings);
        double across = turns % 2 == 0 ? about.Width : about.Height;
        return PageFrame.Of(w, h, shape.Angle, OcrProject.SheetOf(settings, shape, turns), shape.Printed, about.Type, settings.Margins == 2 && about.Joined == null ? Project.Format() : null, across / w);
    }

    /// <summary>How the page lies once turned, with the angle its settings give it.</summary>
    static PageShape ShapeOf(OcrProjectPage about, ScanImage upright, int turns, OcrPageSettings settings)
    {
        if (about.Shape == null || about.ShapeTurns != turns) (about.Shape, about.ShapeTurns, about.ShapeAsChosen) = (PageShape.Measure(upright), turns, null);
        var angle = settings.Angle ?? (settings.Straighten == true ? about.Shape.Angle : 0);
        if (angle == about.Shape.Angle) return about.Shape;
        if (about.ShapeAsChosen?.Angle != angle) about.ShapeAsChosen = PageShape.Measure(upright, angle);
        return about.ShapeAsChosen;
    }

    /// <summary>The page is rebuilt from a picture that lacks its letters, or has them blurred: it would be spoilt for good.</summary>
    static bool DrawnBadly(PageReading reading, PdfPage page) =>
        reading != null && (reading.Redrawn || reading.WordCount < FewWords && !LaminaPages.Available && ScannedPdf.MayLoseItsText(page));

    // ---- Looking ----

    /// <summary>The page as it is now, before anything is done to it.</summary>
    public Task<ScanImage> OriginalAsync(int page, int width, CancellationToken ct) => OneAtATime(async () =>
    {
        using var picture = await DrawAsync(page, width, ct).ConfigureAwait(false);
        return Fit(picture, 0, width);
    }, ct);

    /// <summary>The page upright, but as it leans, and what is done with it: to change that by hand.</summary>
    /// <returns>The angle found, the one it is given and what is kept of it.</returns>
    public Task<(ScanImage Picture, int Turns, double Found, double Angle, PageBox Kept)> UprightAsync(int page, int width, CancellationToken ct) => OneAtATime(async () =>
    {
        if (NeedsReading(page)) await TryReadAsync(page, ct).ConfigureAwait(false);
        var (_, turns) = AsWritten(page);
        using var picture = await DrawAsync(page, width, ct).ConfigureAwait(false);
        var upright = Fit(picture, turns, width);
        var settings = Project.SettingsOf(page);
        var shape = ShapeOf(Project.Pages[page], upright, turns, settings);
        return (upright, turns, Project.Pages[page].Shape.Angle, shape.Angle, OcrProject.SheetOf(settings, shape, turns));
    }, ct);

    /// <param name="width">0 = every dot of the drawing.</param>
    static ScanImage Fit(PagePicture picture, int turns, int width)
    {
        double w = turns % 2 != 0 ? picture.Height : picture.Width, h = turns % 2 != 0 ? picture.Width : picture.Height;
        return picture.Turned(turns, width <= 0 ? int.MaxValue : Math.Max(1, (int)Math.Round(Math.Max(w, h) * Math.Min(1, width / w))));
    }

    /// <summary>
    /// The page as it will be with its settings, read first when its turn is not known. In a PDF, whether the pages with no choice of their own (<see cref="OcrPageSettings.Layers"/>)
    /// end as layers also depends on what the whole file takes, which is only known when writing it: here they are seen as layers.
    /// </summary>
    /// <param name="width">In pixels.</param>
    public Task<PagePreview> PreviewAsync(int page, int width, CancellationToken ct) => OneAtATime(async () =>
    {
        var about = Project.Pages[page];
        var settings = Project.SettingsOf(page);
        var layers = settings.Layers != false && about.WhyNotLayers == null;
        var whyNot = settings.Layers != false ? about.WhyNotLayers : null;
        var (drawWidth, dpi) = (0, 0.0);
        long before = Project.IsPdf ? 0 : (about.Joined?.Parts.Select(p => p.File) ?? new[] { about.File }).Sum(f => new FileInfo(f).Length);
        if (!Project.IsPdf && about.Half is { } half) before = new FileInfo(half.Whole.File).Length / 2;
        if (layers && Project.IsPdf)
        {
            using var opened = new Opened(about.File, PdfDocumentOpenMode.Import);
            (drawWidth, dpi) = ResolutionOf(page, opened.Document.Pages[about.Index]);
            before = SizeOf(opened.Document.Pages[about.Index]) / (about.Half == null ? 1 : 2); // it has the picture of both
        }
        if (NeedsReading(page)) Keep(page, drawWidth, await ReadPageAsync(page, drawWidth, ct).ConfigureAwait(false));
        var (reading, turns) = AsWritten(page);
        if (layers && Project.IsPdf && settings.Layers != true)
            using (var opened = new Opened(about.File, PdfDocumentOpenMode.Import))
                if (DrawnBadly(reading, opened.Document.Pages[about.Index])) (layers, whyNot) = (false, _engine.Name + " no la dibuja bien");

        if (_keptPage != page || _keptWidth != drawWidth || _kept == null) Keep(page, drawWidth, await DrawAsync(page, drawWidth, ct).ConfigureAwait(false));
        if (!layers) return new PagePreview { Picture = Fit(_kept, turns, width), WhyNotLayers = whyNot };

        // Drawn from the very PDF it makes, so what is seen is what will be written
        var built = Layers(page, _kept, Project.IsPdf ? dpi : DpiOf(page, _kept, true), turns, settings, reading);
        var file = WorkFile.NewPath(".pdf");
        try
        {
            var writer = new ScanPdfWriter();
            Add(writer, built);
            writer.Save(file);
            using var made = await _engine.OpenAsync(file, ct).ConfigureAwait(false);
            using var drawn = await made.DrawAsync(0, width, ct).ConfigureAwait(false);
            return new PagePreview { Picture = Fit(drawn, 0, width), Layers = true, Bytes = new FileInfo(file).Length, OriginalBytes = before, Kind = built.Layers.Kind, Angle = built.Angle };
        }
        finally { TryDelete(file); }
    }, ct);

    /// <summary>Bytes of what the page draws, its pictures above all. Fonts are left out: they belong to the whole document.</summary>
    static long SizeOf(PdfPage page)
    {
        var seen = new HashSet<PdfDictionary>();
        long Of(PdfDictionary drawn)
        {
            if (drawn == null || !seen.Add(drawn)) return 0;
            long bytes = (drawn.Stream?.Length ?? 0) + Of(drawn.Elements.GetDictionary("/SMask")) + Of(drawn.Elements.GetDictionary("/Mask"));
            return bytes + OfResources(drawn.Elements.GetDictionary("/Resources"));
        }
        long OfResources(PdfDictionary resources)
        {
            var objects = resources?.Elements.GetDictionary("/XObject");
            return objects == null ? 0 : objects.Elements.Keys.Sum(name => Of(objects.Elements.GetDictionary(name)));
        }
        try { return OfResources(page.Resources) + page.Contents.Elements.OfType<PdfSharp.Pdf.Advanced.PdfReference>().Sum(part => Of(part.Value as PdfDictionary)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return 0; } // only something to tell
    }

    void Keep(int page, int width, PagePicture picture)
    {
        _kept?.Dispose();
        (_keptPage, _keptWidth, _kept) = (page, width, picture);
    }

    static void TryDelete(string file) { try { if (file != null && File.Exists(file)) File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    /// <summary>A PDF opened with PDFsharp, or a copy of its pages when it cannot be changed as it is (a broken trailer /Info).</summary>
    sealed class Opened : IDisposable
    {
        readonly string _rebuilt;
        public PdfDocument Document { get; }

        public Opened(string path, PdfDocumentOpenMode mode)
        {
            try { Document = PdfReader.Open(path, mode); }
            catch (InvalidOperationException)
            {
                try
                {
                    _rebuilt = WorkFile.NewPath(".pdf");
                    PdfPages.Extract(path, Enumerable.Range(1, PdfPages.Inspect(path).PageCount), _rebuilt);
                    Document = PdfReader.Open(_rebuilt, mode);
                }
                catch (Exception ex) { TryDelete(_rebuilt); throw Unusable(ex); }
            }
            catch (Exception ex) { throw Unusable(ex); }
        }

        static InvalidOperationException Unusable(Exception ex) => new("no se puede modificar este PDF (¿está protegido o dañado?): " + ex.Message);

        public void Dispose() { Document?.Dispose(); TryDelete(_rebuilt); }
    }
}
