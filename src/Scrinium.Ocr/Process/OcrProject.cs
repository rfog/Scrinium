using Scrinium.Core;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

/// <summary>What can be chosen for a page. Null = as in the whole document, and there, as usual.</summary>
internal sealed class OcrPageSettings
{
    /// <summary>The language is found out by reading, also when the document has one chosen by hand.</summary>
    public const string Detect = "";

    /// <summary>Two-letter key.</summary>
    public string Language { get; set; }

    /// <summary>Quarter turns clockwise, from the page as displayed. Null = found out by reading.</summary>
    public int? Turns { get; set; }

    /// <summary>Text weight: 0 thin, 1 normal, 2 bold.</summary>
    public int? Thickness { get; set; }

    /// <summary>Colour of the black and grey lettering: 0 as on paper, 1 darker, 2 black.</summary>
    public int? Blackness { get; set; }

    /// <summary>Paper and pictures: 0 compact, 1 normal, 2 fine.</summary>
    public int? Background { get; set; }
    public bool? RemoveSpecks { get; set; }

    /// <summary>The paper of a page rebuilt as layers: 0 as it is, 1 under an even light (it was photographed), 2 white.</summary>
    public int? Paper { get; set; }

    /// <summary>A page whose lines lean is turned a little. Only in a page rebuilt as layers, as the next three.</summary>
    public bool? Straighten { get; set; }

    /// <summary>Degrees clockwise the page is turned besides, chosen by hand; it goes before <see cref="Straighten"/>.</summary>
    public double? Angle { get; set; }

    /// <summary>0 as they are, 1 without what is not of the page (the black of the scanner, the table, the next page), 2 also with all the pages the same size and the text in the same place.</summary>
    public int? Margins { get; set; }

    /// <summary>What is kept of the page, chosen by hand.</summary>
    public PageCrop Crop { get; set; }

    /// <summary>
    /// True: rebuilt as layers (MRC). False: the original page. Null: layers if the page is only a scanned picture and, in a PDF, the file gets clearly smaller.
    /// </summary>
    public bool? Layers { get; set; }

    /// <summary>False = it is not read: a page keeps the text it has, and one rebuilt as layers is left without any.</summary>
    public bool? Recognise { get; set; }

    /// <summary>The page goes on with the text of its earlier OCR, also when it is rebuilt as layers; one without any is read. Only in a PDF.</summary>
    public bool? KeepText { get; set; }

    /// <summary>The page is left out of the new PDF.</summary>
    public bool? Skip { get; set; }

    public OcrPageSettings Over(OcrPageSettings document) => new()
    {
        Language = Language ?? document.Language, Turns = Turns ?? document.Turns, Thickness = Thickness ?? document.Thickness, Background = Background ?? document.Background,
        Blackness = Blackness ?? document.Blackness, Paper = Paper ?? document.Paper, RemoveSpecks = RemoveSpecks ?? document.RemoveSpecks, Layers = Layers ?? document.Layers, Recognise = Recognise ?? document.Recognise, KeepText = KeepText ?? document.KeepText, Skip = Skip ?? document.Skip,
        Straighten = Straighten ?? document.Straighten, Angle = Angle ?? document.Angle, Margins = Margins ?? document.Margins, Crop = Crop ?? document.Crop,
    };

    public static OcrPageSettings From(OcrSettings settings) => new() { Thickness = settings.ScanThickness, Background = settings.ScanBackground, RemoveSpecks = settings.ScanRemoveSpecks };
}

/// <summary>A bookmark. It holds the page, not its place, that changes when others are cut or joined.</summary>
/// <param name="Level">0, or 1 when it is inside the one before of level 0.</param>
internal sealed record Chapter(OcrProjectPage Page, string Title, int Level);

internal sealed class OcrProjectPage
{
    /// <summary>The PDF it is in, or the image it is.</summary>
    public string File { get; set; }

    /// <summary>From 0, in <see cref="File"/>.</summary>
    public int Index { get; set; }

    /// <summary>It is half of a page that was cut in two; null = it is a whole one.</summary>
    public PageHalf Half { get; init; }

    /// <summary>Only what was chosen for this page.</summary>
    public OcrPageSettings Own { get; set; } = new();

    /// <summary>Null = not read yet.</summary>
    public PageReading Reading { get; set; }

    /// <summary>What was found to be in it when it was read; null = not looked at yet. It outlives <see cref="Reading"/>.</summary>
    public PageType? FoundType { get; set; }

    /// <summary>The one a person says it is; null = the one found.</summary>
    public PageType? ChosenType { get; set; }
    public PageType? Type => ChosenType ?? FoundType;

    /// <summary>The words that may have been read badly, in their order; null = not looked for.</summary>
    public List<TextToken> Doubts { get; set; }

    /// <summary>So many that it is worth a look: any page has a name or a word of another time that no dictionary knows.</summary>
    public bool ReadBadly => Doubts?.Count >= 3 && Doubts.Count >= 0.01 * Reading?.WordCount;

    /// <summary>The turn found out by reading it, kept while the page has another one chosen by hand.</summary>
    public int? FoundTurns { get; set; }

    /// <summary>Its usual colour; null when it is not known or no paper is seen.</summary>
    public double[] PaperColour { get; set; }

    /// <summary>How it lies, once turned <see cref="ShapeTurns"/> quarters; null when it was not looked at.</summary>
    public PageShape Shape { get; set; }
    public int ShapeTurns { get; set; }

    /// <summary>The same with the angle chosen for it instead of the one found.</summary>
    public PageShape ShapeAsChosen { get; set; }

    /// <summary>Size of the paper as displayed, known once it is read; only to compare it with the other pages. 0 = not known.</summary>
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>The turn of a blank page, that cannot be read, taken from the shape of the others (<see cref="OcrProject.GuessTurnsOfBlanks"/>); null = none.</summary>
    public int? GuessedTurns { get; set; }

    /// <summary>Why it cannot be rebuilt as layers, for the user; null = it can.</summary>
    public string WhyNotLayers { get; set; }

    /// <summary>Letters the page itself shows (<see cref="ScannedPdf.VisibleLetters"/>).</summary>
    public int VisibleLetters { get; set; }

    /// <summary><see cref="ScannedPdf.KeepsItsText"/>, known once it is read.</summary>
    public bool HasItsText => Reading != null && ScannedPdf.KeepsItsText(VisibleLetters, Reading.Text);

    /// <summary>What went wrong with it the last time, for the user.</summary>
    public string Problem { get; set; }

    /// <summary>The pages it is made of; null = it is one of the document.</summary>
    public JoinedPages Joined { get; init; }

    /// <summary>The place of the page it is now part of, so it is no longer one of its own; null = it still is.</summary>
    public int? PartOf { get; set; }
}

/// <summary>A PDF, or several images that will be one, with the settings of the document and those of each page.</summary>
internal sealed partial class OcrProject
{
    public bool IsPdf { get; }

    /// <summary>One for each of the source, always in its place: a page joined to another is still here, but does not count (<see cref="OcrProjectPage.PartOf"/>).</summary>
    public IReadOnlyList<OcrProjectPage> Pages => _pages;
    readonly List<OcrProjectPage> _pages;
    public OcrPageSettings Document { get; set; }

    /// <summary>The PDF, or the first image.</summary>
    public string File { get; }

    /// <summary>The PDF with a page for each one here: a copy of <see cref="File"/> when some were cut in two, and it itself when none was.</summary>
    public string Working { get; set; }

    public OcrProject(bool isPdf, IReadOnlyList<OcrProjectPage> pages, OcrPageSettings document) { IsPdf = isPdf; _pages = pages.ToList(); Document = document; Working = File = pages.Count > 0 ? pages[0].File : null; }

    readonly Dictionary<PageType, OcrPageSettings> _ofTypes = Enum.GetValues<PageType>().ToDictionary(t => t, _ => new OcrPageSettings());

    /// <summary>What was chosen for all the pages of a type: it goes before the document's, and what was chosen for a page before both.</summary>
    public OcrPageSettings OfType(PageType type) => _ofTypes[type];
    public void ResetType(PageType type) => _ofTypes[type] = new();
    public void SetType(PageType type, OcrPageSettings settings) => _ofTypes[type] = settings ?? new();

    public OcrPageSettings SettingsOf(int page)
    {
        var settings = Pages[page].Own.Over(InheritedBy(page));
        if (Pages[page].PartOf != null) settings.Skip = true;
        return settings;
    }

    // ---- Joined pages ----

    /// <summary>More than these would be drawn with too few dots each.</summary>
    public const int MostJoined = 6;

    /// <summary>The page in that place, or the one it is part of now.</summary>
    public int PlaceOf(int page) => Pages[page].PartOf ?? page;

    /// <summary>The numbers of the page in the source, from 1: «82», or «82-83» when it is made of several.</summary>
    public string NumberOf(int page) => Pages[page].Joined is { } joined ? $"{page + 1}-{page + joined.Parts.Count}" : (page + 1).ToString();

    /// <summary>All the places the chosen pages take, in order; null when they cannot be made one: they do not follow each other, or are too many.</summary>
    public List<int> PlacesToJoin(IEnumerable<int> chosen)
    {
        var places = chosen.Select(PlaceOf).Distinct().SelectMany(p => Enumerable.Range(p, Pages[p].Joined?.Parts.Count ?? 1)).Order().ToList();
        return places.Count is < 2 or > MostJoined || places[^1] - places[0] != places.Count - 1 ? null : places;
    }

    /// <summary>The page of the source in that place, whatever it is in now.</summary>
    public OcrProjectPage Unjoined(int page) => PlaceOf(page) is var place && Pages[place].Joined is { } joined ? joined.Parts[page - place] : Pages[page];

    /// <summary>
    /// How pages are joined when nobody says. They go as they are displayed, and it is the new page that is turned: a mural printed lying has its two halves turned the same way,
    /// and turning each one before would leave them side by side instead of one over the other. Only if they are turned different ways, chosen by hand or contrary, each one goes with its own.
    /// In a document that was scanned lying, side by side is one over another.
    /// </summary>
    public (List<int> Turns, JoinLayout Layout) HowToJoin(IReadOnlyList<int> places)
    {
        var parts = places.Select(Unjoined).ToList();
        int Known(OcrProjectPage page) => (((page.Own.Turns ?? page.FoundTurns ?? 0) % 4) + 4) % 4;
        var alike = parts.Select(Known).Distinct().Count() == 1;
        var contrary = parts.Select(Known).Distinct().ToList() is { Count: 2 } two && Math.Abs(two[0] - two[1]) == 2;
        if (!alike)
        {
            var turns = parts.Select(p => contrary || p.Own.Turns != null ? Known(p) : 0).ToList();
            if (turns.Any(t => t != 0)) return (turns, default);
        }
        var others = Enumerable.Range(0, Pages.Count).Where(i => !places.Contains(i) && Pages[i] is { PartOf: null, Joined: null, Type: PageType.Text or PageType.Mixed }).Select(TurnsOf).ToList();
        var usual = others.GroupBy(t => t).Where(g => g.Count() * 2 > others.Count).Select(g => g.Key).FirstOrDefault();
        return (parts.ConvertAll(_ => 0), JoinLayout.Seen(stacked: false, usual));
    }

    /// <returns>The joined pages there were in those places.</returns>
    public List<JoinedPages> Join(int first, JoinedPages joined)
    {
        var before = Pages[first];
        var old = Enumerable.Range(first, joined.Parts.Count).Select(Separate).Where(j => j != null).ToList();
        for (var i = 0; i < joined.Parts.Count; i++) joined.Parts[i].PartOf = first;
        // The same pages placed in another way are still the same page
        var same = before.Joined?.Parts.Count == joined.Parts.Count;
        var own = same ? before.Own : joined.Parts[0].Own.Over(new());
        if (!same) (own.Turns, own.Skip, own.Angle, own.Crop) = (null, null, null, null);
        _pages[first] = new OcrProjectPage
        {
            File = joined.File, Joined = joined, Own = own, ChosenType = same ? before.ChosenType : null,
            WhyNotLayers = joined.Parts.Select(p => p.WhyNotLayers).FirstOrDefault(why => why != null), VisibleLetters = joined.Parts.Sum(p => p.VisibleLetters),
        };
        return old;
    }

    /// <returns>What it was; null when it was not a joined page.</returns>
    public JoinedPages Separate(int page)
    {
        if (Pages[page].Joined is not { } joined) return null;
        for (var i = 0; i < joined.Parts.Count; i++)
        {
            joined.Parts[i].PartOf = null;
            _pages[page + i] = joined.Parts[i];
        }
        return joined;
    }

    /// <summary>Words that are in no dictionary and somebody said are right.</summary>
    public HashSet<string> Accepted { get; } = new();

    // ---- What the PDF says of itself ----

    /// <summary>Null = as it was.</summary>
    public string Title { get; set; }
    public string Author { get; set; }

    /// <summary>The bookmarks of the new PDF, in order; null = those it had.</summary>
    public List<Chapter> Chapters { get; set; }

    /// <summary>How many bookmarks the PDF has.</summary>
    public int Bookmarks { get; set; }

    /// <summary>Where a page is now, whatever was done to it since: in the place of the one it was joined to, or that of its first half. -1 = nowhere.</summary>
    public int WhereIs(OcrProjectPage page)
    {
        for (var pass = page; pass != null; pass = pass.Half?.Whole)
            for (var i = 0; i < Pages.Count; i++)
                if (Unjoined(i) is var here && (here == pass || here.Half?.Whole == pass)) return PlaceOf(i);
        return -1;
    }

    /// <summary>Those found in what was read, for the pages that will be in the new PDF.</summary>
    public List<Chapter> FindChapters() =>
        ChapterFinder.Find(Enumerable.Range(0, Pages.Count).Where(i => SettingsOf(i).Skip != true).Select(i => (i, Pages[i].Reading?.Level(Pages[i].Shape?.Angle ?? 0))).ToList()).ConvertAll(c => new Chapter(Unjoined(c.Page), c.Title, c.Level));

    // ---- Pages cut in two ----

    public bool CanSplit(int page) => Pages[page] is { PartOf: null, Joined: null, Half: null };

    /// <summary>Its two halves are there, each one alone.</summary>
    public bool CanMend(int page) => Pages[page] is { PartOf: null, Joined: null, Half: { } half } && (half.Second ? page - 1 : page + 1) is var other && Pages[other] is { PartOf: null, Joined: null };

    public void Split(int page, OcrProjectPage first, OcrProjectPage second)
    {
        Move(page, 1);
        _pages[page] = first;
        _pages.Insert(page + 1, second);
    }

    /// <param name="page">The first half.</param>
    public void Mend(int page)
    {
        Move(page, -1);
        _pages[page] = _pages[page].Half.Whole;
        _pages.RemoveAt(page + 1);
    }

    /// <summary>The joined pages after that one have another place.</summary>
    void Move(int after, int by)
    {
        foreach (var page in _pages.Concat(_pages.SelectMany(p => p.Joined?.Parts ?? Array.Empty<OcrProjectPage>())).Distinct().ToList()) if (page.PartOf > after) page.PartOf += by;
    }

    double[] _paper;

    /// <summary>While the PDF is written, the pages read meanwhile change neither the usual paper nor the usual size.</summary>
    public void KeepUsual(bool on) => (_paper, _format) = on ? (UsualPaper(), UsualFormat()) : (null, null);

    double[] UsualPaper()
    {
        var known = Pages.Where(p => p.PaperColour != null && p.PartOf == null).Select(p => p.PaperColour).ToList();
        return known.Count == 0 ? null : Enumerable.Range(0, 3).Select(k => known.Select(c => c[k]).Order().ElementAt(known.Count / 2)).ToArray();
    }

    /// <summary>
    /// The colour the paper of a page is given when only its light is evened: the usual one of the document, so all the pages look like those of one book although each
    /// photograph came out of another tone. Null = its own: it is of another paper, as the inside of the covers, or the others are not known.
    /// </summary>
    public double[] PaperOf(int page)
    {
        if (Pages[page].PaperColour is not { } own) return null;
        var usual = _paper ?? UsualPaper();
        if (usual == null) return null;
        if (PaperLight.Tinted(own) != PaperLight.Tinted(usual)) return null;
        return Enumerable.Range(0, 3).Sum(k => Math.Abs(usual[k] - own[k])) <= 60 ? usual : null;
    }

    /// <summary>Those the page has when nothing is chosen for it.</summary>
    public OcrPageSettings InheritedBy(int page) => Pages[page].Type is { } type ? _ofTypes[type].Over(Document) : Document;

    /// <summary>The page is read in one way or another because of its type, so reading it that way must not change the type.</summary>
    public bool TypeSaysHowToRead(int page) =>
        Pages[page] is { Type: { } type, Own: var own } && (own.Turns == null && _ofTypes[type].Turns != null || own.Language == null && _ofTypes[type].Language != null);

    /// <summary>Quarter turns clockwise the page has in the new PDF, as far as is known: finding it out takes reading it, so one that is not read is left as it is.</summary>
    public int TurnsOf(int page)
    {
        var settings = SettingsOf(page);
        return (((settings.Turns ?? GuessedTurns(page) ?? Pages[page].FoundTurns ?? 0) % 4) + 4) % 4;
    }

    /// <summary>The type and the turn of every page are known, save those left out or that cannot be read.</summary>
    public bool IsPrepared => Pages.Select((p, i) => p.Type != null || p.Problem != null || SettingsOf(i).Skip == true).All(done => done);

    /// <summary>The turn it has only because of its shape; null when it was chosen by hand or found out by reading.</summary>
    public int? GuessedTurns(int page) => Pages[page].Type == PageType.Blank && SettingsOf(page).Turns == null ? Pages[page].GuessedTurns : null;

    /// <summary>
    /// Stands or lays the blank pages as most of the others, once these are upright. Which side a blank page is turned to cannot be told from it:
    /// it goes as the nearest page that was scanned lying the same way, better one of its own side of the sheet, as those of the left are often turned the opposite way from those of the right.
    /// </summary>
    /// <param name="on">False = they go back to what was read.</param>
    public void GuessTurnsOfBlanks(bool on)
    {
        foreach (var page in Pages) page.GuessedTurns = null;
        if (!on) return;
        // How each page is: 1 taller than wide, -1 wider than tall, 0 neither
        static int Shape(OcrProjectPage page, int turns)
        {
            if (page.Width <= 0 || page.Height <= 0) return 0;
            var ratio = turns % 2 == 0 ? page.Height / page.Width : page.Width / page.Height;
            return ratio > 1.1 ? 1 : ratio < 1 / 1.1 ? -1 : 0;
        }
        static double Longest(OcrProjectPage page) => Math.Max(page.Width, page.Height);
        var others = Enumerable.Range(0, Pages.Count).Where(i => Pages[i].Width > 0 && Pages[i] is { PartOf: null, Joined: null, Type: { } type } && type != PageType.Blank).ToList();
        int tall = others.Count(i => Shape(Pages[i], TurnsOf(i)) > 0), wide = others.Count(i => Shape(Pages[i], TurnsOf(i)) < 0);
        var usual = tall * 2 > others.Count ? 1 : wide * 2 > others.Count ? -1 : 0;
        if (usual == 0) return;
        var like = others.Where(i => Shape(Pages[i], TurnsOf(i)) == usual).ToList();
        var longest = like.Select(i => Longest(Pages[i])).OrderBy(l => l).ElementAt(like.Count / 2);

        for (var i = 0; i < Pages.Count; i++)
        {
            var page = Pages[i];
            var found = page.FoundTurns ?? 0;
            if (page.Type != PageType.Blank || Shape(page, found) != -usual) continue;
            // The blank inside of a cover, opened flat, is not a page lying down
            if (Longest(page) > longest * 1.25 || Longest(page) < longest * 0.75) continue;
            var asScanned = Shape(page, 0);
            page.GuessedTurns = asScanned == usual ? 0
                : like.Where(o => TurnsOf(o) % 2 != 0 && Shape(Pages[o], 0) == asScanned).OrderBy(o => Math.Abs(o - i) + ((o - i) % 2 == 0 ? 0 : 6)).Select(o => (int?)TurnsOf(o)).FirstOrDefault() ?? 1;
        }
    }

    /// <summary>The page has a turn that nobody chose, neither for it nor for the document.</summary>
    public bool TurnedByItself(int page) => Pages[page].PartOf == null && SettingsOf(page).Turns == null && TurnsOf(page) != 0;

    /// <summary>The page keeps the turn it has now, plus <paramref name="more"/> quarters clockwise, whatever is found out later.</summary>
    public void FixTurn(int page, int more) => Pages[page].Own.Turns = (((TurnsOf(page) + more) % 4) + 4) % 4;

    /// <summary>Changes the settings of one page or of a group.</summary>
    /// <param name="pages">From 0.</param>
    public void Change(IEnumerable<int> pages, Action<OcrPageSettings> change) { foreach (var page in pages) change(Pages[page].Own); }

    /// <summary>The pages go back to the settings of the document.</summary>
    public void Reset(IEnumerable<int> pages) { foreach (var page in pages) Pages[page].Own = new(); }

    /// <summary>«1-3, 8, 12-» as pages from 0, in order and without repeats; null when it cannot be understood or names a page that is not there.</summary>
    public static List<int> ParsePages(string text, int count)
    {
        var found = new SortedSet<int>();
        foreach (var part in (text ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || ends.Length == 2 && ends[0].Length + ends[1].Length == 0) return null;
            if (!Number(ends[0], 1, out var first) || !Number(ends[^1], ends.Length == 2 ? count : 0, out var last)) return null;
            if (first < 1 || last > count || first > last) return null;
            for (var page = first; page <= last; page++) found.Add(page - 1);
        }
        return found.Count == 0 ? null : found.ToList();
    }

    static bool Number(string text, int missing, out int number)
    {
        number = missing;
        return text.Length == 0 && missing > 0 || int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number);
    }
}
