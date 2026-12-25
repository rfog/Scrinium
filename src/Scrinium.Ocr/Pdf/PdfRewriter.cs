using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Ocr;
using Pig = UglyToad.PdfPig;

namespace Scrinium.Search.Extraction;

/// <summary>
/// A copy of a PDF with its text changed (translated) and everything else as it was: pictures, drawings, links and bookmarks. <see cref="Read"/> gives the paragraphs,
/// and <see cref="Write"/> takes the letters of each one out of the page and writes the new text in the same room, smaller if it needs to be.
/// Knows nothing of translating, so that other programs can use it.
/// </summary>
public sealed class PdfRewriter
{
    /// <summary>The smallest the letters get, against the original's, before letting the text go on below its place.</summary>
    const double Smallest = 0.55;

    /// <summary>A text of the same block, that goes on in other columns.</summary>
    sealed class Story
    {
        public int Page;
        public readonly List<PdfTextBlock> Blocks = new();
        public readonly List<PdfParagraph> Paragraphs = new();
        public int FirstSegment = -1; // none: nothing to translate
        public string[] New;
        public double Scale = 1;
        public List<Placed> Layout;
        public PdfScanText.Paper Paper; // of its page, when it is a scan
        public IEnumerable<int> Pieces => Blocks.SelectMany(b => b.Pieces);
    }

    sealed record Placed(PdfTextBlock Block, double X, double Baseline, string Text, PdfTextStyle Style, double Size, double Stretch);

    readonly string _path;
    readonly (long, DateTime) _stamp;
    readonly List<Story> _stories = new();
    readonly List<string> _segments = new();

    /// <summary>The paragraphs, in reading order. A mark ⟦n⟧ is where the letter changes (bold, italics, colour) and has to be in the new text too.</summary>
    public IReadOnlyList<string> Segments => _segments;

    public int Pages { get; private set; }

    /// <summary>Pages with text that is seen and cannot be changed: something in them was not understood.</summary>
    public int LockedPages { get; private set; }

    /// <summary>Letters that are seen, and letters of a scan's invisible text.</summary>
    public int SeenLetters { get; private set; }
    public int HiddenLetters { get; private set; }

    /// <summary>Pages that are a picture with the hidden text of an OCR, and whose letters were found in it.</summary>
    public int ScannedPages { get; private set; }

    /// <summary>There is text that can be changed: what is seen, or what the pictures of a scan show.</summary>
    public bool CanChange => _segments.Count > 0 && (SeenLetters > HiddenLetters || ScannedPages > 0);

    PdfRewriter(string path) { _path = path; _stamp = Stamp(path); }

    static (long, DateTime) Stamp(string path) { var file = new FileInfo(path); return (file.Length, file.LastWriteTimeUtc); }

    static FileStream Shared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    // ---- Reading ----

    /// <param name="progress">Told the number of each scanned page, that take longer.</param>
    public static PdfRewriter Read(string path, CancellationToken ct = default, Action<int> progress = null) => PdfFontTolerance.Read(options =>
    {
        var result = new PdfRewriter(path);
        using var stream = Shared(path);
        using var second = Shared(path);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Modify);
        var (faces, bold) = Faces(document);
        using var letters = Pig.PdfDocument.Open(second, options);
        result.Pages = document.PageCount;
        SystemFonts.Use();
        using var ruler = new Ruler();
        var scan = new Scan(path, ruler, progress, ct);
        try
        {
            for (var i = 0; i < document.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                result.ReadPage(i, document.Pages[i], letters.GetPage(i + 1), faces, bold, scan);
            }
        }
        finally { scan.Drawer?.Dispose(); }
        foreach (var page in scan.Text.Finish())
        {
            result.ScannedPages++;
            result.Add(page.Index, page.Blocks, page.Clean);
        }
        return result;
    });

    /// <summary>The scanned pages of a document, whose picture is only drawn if there is one.</summary>
    sealed class Scan(string path, Ruler ruler, Action<int> progress, CancellationToken ct)
    {
        bool _tried;
        public LaminaPages Drawer;
        public readonly PdfScanText Text = new(ruler);
        public bool Look(int index, PdfPage page, Pig.Content.Page letters)
        {
            if (!_tried) { _tried = true; Drawer = LaminaPages.Open(path, ct); }
            double wide = new Placement(page).SeenWidth, high = new Placement(page).SeenHeight;
            if (Drawer == null || wide < 1 || high < 1) return false;
            progress?.Invoke(index + 1);
            if (Drawer.Draw(index, (int)Math.Round(PdfScanText.LongSide * Math.Min(1, wide / high)), ct) is not { } picture) return false;
            return Text.Add(index, letters, picture, wide);
        }
    }

    void ReadPage(int index, PdfPage page, Pig.Content.Page letters, Func<string, PdfFace> faces, Func<string, bool> bold, Scan scan)
    {
        if (letters.Letters.Count == 0) return;
        var pieces = PdfTextLayer.Of(page).Pieces;
        if (pieces == null || !Match(pieces, letters, page))
        {
            LockedPages++;
            SeenLetters += letters.Letters.Count(l => l.RenderingMode != UglyToad.PdfPig.Core.TextRenderingMode.Neither);
            return;
        }
        int hidden = 0, seen = 0;
        foreach (var letter in letters.Letters)
            if (pieces[letter.TextSequence - 1].Unseen) hidden++; else seen++;
        HiddenLetters += hidden;
        SeenLetters += seen;
        if (hidden > seen) { if (!scan.Look(index, page, letters)) LockedPages++; return; }

        var blocks = PdfTextBlocks.Of(letters, faces, bold).Where(b => !b.Pieces.Any(p => pieces[p - 1].Unseen)).ToList();
        Add(index, blocks);
    }

    void Add(int index, List<PdfTextBlock> blocks, PdfScanText.Paper paper = null)
    {
        foreach (var block in blocks)
        {
            if (block.Previous != null) continue;
            var story = new Story { Page = index, Paper = paper };
            for (var b = block; b != null; b = b.Next)
            {
                story.Blocks.Add(b);
                var from = 0;
                if (story.Paragraphs.Count > 0) { Append(story.Paragraphs[^1], b.Paragraphs[0]); from = 1; }
                story.Paragraphs.AddRange(b.Paragraphs.Skip(from));
            }
            _stories.Add(story);
            if (!story.Paragraphs.Any(p => HasWords(p.Plain))) continue; // page numbers, figures
            // In a text that follows a curve, the few letters that happen to have the same slope are no word
            if (block.Angle % 90 != 0 && story.Paragraphs.Sum(p => p.Plain.Count(char.IsLetter)) < 5) continue;
            story.FirstSegment = _segments.Count;
            _segments.AddRange(story.Paragraphs.Select(p => p.Text));
        }
    }

    static readonly Regex Word = new(@"\p{L}{2,}", RegexOptions.Compiled);
    static readonly Regex Mark = new(@"⟦(\d+)⟧", RegexOptions.Compiled);
    static bool HasWords(string text) => Word.IsMatch(text);

    static void Append(PdfParagraph paragraph, PdfParagraph rest)
    {
        var shift = paragraph.Styles.Count;
        var text = Mark.Replace(rest.Text, m => "⟦" + (int.Parse(m.Groups[1].Value) + shift) + "⟧");
        var glued = paragraph.Text.Length > 1 && paragraph.Text[^1] is '-' or '\u2010' or '\u2011' && char.IsLower(rest.Plain[0]);
        var head = glued ? paragraph.Text[..^1] : paragraph.Text + " ";
        if (paragraph.Styles[^1] == rest.Styles[0])
        {
            // One mark less: those of the rest count from the last style of the first part
            text = Mark.Replace(rest.Text, m => "⟦" + (int.Parse(m.Groups[1].Value) + shift - 1) + "⟧");
            paragraph.Styles.AddRange(rest.Styles.Skip(1));
        }
        else
        {
            head += "⟦" + (shift - 1) + "⟧";
            paragraph.Styles.AddRange(rest.Styles);
        }
        paragraph.Text = head + text;
    }

    /// <summary>Whether the pieces of the content are those PdfPig numbered: all it saw are there, and each begins where its first letter is.</summary>
    static bool Match(IReadOnlyList<PdfTextLayer.Piece> pieces, Pig.Content.Page letters, PdfPage page)
    {
        var place = new Placement(page);
        int good = 0, bad = 0;
        foreach (var group in letters.Letters.GroupBy(l => l.TextSequence))
        {
            if (group.Key < 1 || group.Key > pieces.Count) return false;
            var piece = pieces[group.Key - 1];
            if (!piece.Anchored) continue;
            var letter = group.First();
            var (x, y) = place.Seen(piece.X, piece.Y);
            // A TJ can begin with a move
            if (Math.Abs(x - letter.StartBaseLine.X) < letter.PointSize * 1.5 + 1 && Math.Abs(y - letter.StartBaseLine.Y) < letter.PointSize * 1.5 + 1) good++; else bad++;
        }
        return good > 0 && bad <= (good + bad) * 0.03;
    }

    /// <summary>From where something is in the content of a page to where PdfPig says it is (the part that is seen, turned as it is shown, up from the bottom), and back.</summary>
    sealed class Placement
    {
        readonly double _left, _bottom, _width, _height;
        public readonly int Rotate;
        public Placement(PdfPage page)
        {
            var box = PdfNewLayer.SeenBox(page);
            (_left, _bottom, _width, _height) = (box.X1, box.Y1, box.Width, box.Height);
            Rotate = ((page.Elements.GetInteger("/Rotate") % 360) + 360) % 360;
        }
        public double SeenHeight => Rotate % 180 == 0 ? _height : _width;
        public double SeenWidth => Rotate % 180 == 0 ? _width : _height;
        public (double X, double Y) Seen(double x, double y)
        {
            (x, y) = (x - _left, y - _bottom);
            return Rotate switch { 90 => (y, _width - x), 180 => (_width - x, _height - y), 270 => (_height - y, x), _ => (x, y) };
        }
        public (double X, double Y) Stored(double x, double y)
        {
            (x, y) = Rotate switch { 90 => (_width - y, x), 180 => (_width - x, _height - y), 270 => (y, _height - x), _ => (x, y) };
            return (x + _left, y + _bottom);
        }
    }

    static readonly Regex BoldName = new("bold|black|heavy|demi", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex MediumName = new("-?medium", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex LightName = new("-?(regular|book|light|roman)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex MonoName = new("mono|courier|consol|code|typewriter", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex SansName = new("sans|graphik|helvet|arial|gothic|grotes|frutiger|univers|futura|calibri|verdana|tahoma|segoe|roboto|inter|gill|myriad|avenir|lato|montserrat|opensans|^din", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex SerifName = new("serif|times|garamond|bask|georgia|minion|bodoni|caslon|palat|bookman|cambria|century|didot|sabon|spectral|merriweather|lora|playfair|crimson|cormorant|planti[jn]|constantia|perpetua|goudy|jenson|bembo|galliard|literata|alegreya|libertine|gentium|utopia|charter|roman|^cm(r|b|ti|sl)\\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The kind of each font: by its name when it is a known one, otherwise by what its descriptor says.</summary>
    static (Func<string, PdfFace> Face, Func<string, bool> Bold) Faces(PdfDocument document)
    {
        var flags = new Dictionary<string, int>();
        foreach (var descriptor in document.Internals.GetAllObjects().OfType<PdfDictionary>().Where(d => d.Elements.ContainsKey("/FontName") && d.Elements.ContainsKey("/Flags")))
            flags[descriptor.Elements.GetName("/FontName").TrimStart('/')] = descriptor.Elements.GetInteger("/Flags");
        static string Bare(string name) => name.IndexOf('+') == 6 ? name[7..] : name;
        // «Medium» is the emphasis of a family that has a lighter one here, and the normal letter of others
        var lighter = flags.Keys.Select(Bare).Where(n => LightName.IsMatch(n)).Select(n => LightName.Replace(n, "")).ToHashSet();
        return (Face, name => BoldName.IsMatch(name) || MediumName.IsMatch(name) && lighter.Contains(MediumName.Replace(Bare(name), "")));

        PdfFace Face(string name)
        {
            var bare = Bare(name);
            if (MonoName.IsMatch(bare)) return PdfFace.Mono;
            if (SansName.IsMatch(bare)) return PdfFace.Sans;
            if (SerifName.IsMatch(bare)) return PdfFace.Serif;
            return !flags.TryGetValue(name, out var said) ? PdfFace.Sans : (said & 1) != 0 ? PdfFace.Mono : (said & 2) != 0 ? PdfFace.Serif : PdfFace.Sans;
        }
    }

    // ---- Writing ----

    /// <summary>What came of <see cref="Write"/>.</summary>
    /// <param name="Changed">Blocks with their new text.</param>
    /// <param name="Kept">Blocks left as they were, as part of their text could not be taken out.</param>
    /// <param name="Small">Blocks whose letters had to be less than three quarters of the original.</param>
    public sealed record Outcome(int Changed, int Kept, int Small);

    /// <param name="translated">One for each segment; null leaves that paragraph with its text.</param>
    public Outcome Write(string target, IReadOnlyList<string> translated, string note = null, CancellationToken ct = default)
    {
        if (translated.Count != _segments.Count) throw new ArgumentException("one text for each segment");
        if (Stamp(_path) != _stamp) throw new IOException("el PDF ha cambiado mientras se traducía");
        SystemFonts.Use();
        using var stream = Shared(_path);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Modify);
        var changed = new List<Story>();
        foreach (var story in _stories)
        {
            story.New = story.Paragraphs.Select((_, i) => story.FirstSegment < 0 ? null : translated[story.FirstSegment + i]).ToArray();
            if (story.New.Where((text, i) => text != null && Mark.Replace(text, "") != story.Paragraphs[i].Plain).Any()) changed.Add(story);
        }
        // The dots of an index go from the end of its title
        foreach (var story in _stories.Where(s => s.Blocks[0].Leader).ToList())
            if (changed.Any(s => s.Page == story.Page && s.Blocks[0].Angle == story.Blocks[0].Angle && s.Blocks.Any(b => b.Lines.Any(l => OnLine(l, story.Blocks[0].Lines[0]))))) changed.Add(story);
        var all = changed.Count;
        // A page number written by the same instruction as the title beside it goes out with it: it is written again as it was
        foreach (var page in changed.GroupBy(s => s.Page).ToList())
        {
            var gone = page.SelectMany(s => s.Pieces).ToHashSet();
            for (var more = true; more;)
            {
                more = false;
                foreach (var story in _stories.Where(s => s.Page == page.Key && !changed.Contains(s) && s.Pieces.Any(gone.Contains)).ToList()) { changed.Add(story); gone.UnionWith(story.Pieces); more = true; }
            }
        }
        // In a scan, a text that stays can be under the paper that covers the one beside it: it is written again too
        foreach (var page in changed.Where(s => s.Paper != null).GroupBy(s => s.Page).ToList())
        {
            var covers = page.SelectMany(Covers).ToList();
            for (var more = true; more;) // what is written again covers its own neighbours
            {
                more = false;
                foreach (var story in _stories.Where(s => s.Page == page.Key && !changed.Contains(s)).ToList())
                    if (Covers(story).Any(c => covers.Any(o => c.Left < o.Right && o.Left < c.Right && c.Bottom < o.Top && o.Bottom < c.Top))) { changed.Add(story); covers.AddRange(Covers(story)); more = true; }
            }
        }
        all = Math.Max(all, changed.Count);

        // All the pages are looked at before changing any: a form can be in several
        var layers = changed.Select(s => s.Page).Distinct().ToDictionary(p => p, p => PdfTextLayer.Of(document.Pages[p]));
        var lengths = Lengths(layers.Keys, ct);
        KeepShared(changed, layers, lengths);

        using var ruler = new Ruler();
        foreach (var page in changed.GroupBy(s => s.Page))
        {
            ct.ThrowIfCancellationRequested();
            var others = _stories.Where(s => s.Page == page.Key).SelectMany(s => s.Blocks).Where(b => !b.Leader).ToList();
            var width = new Placement(document.Pages[page.Key]).SeenWidth;
            foreach (var story in page.Where(s => !s.Blocks[0].Leader)) Fit(story, others, width, ruler);
            // The same letter in the whole page, unless one text needs much less than the others
            foreach (var alike in page.Where(s => !s.Blocks[0].Leader).GroupBy(s => (Math.Round(s.Blocks[0].Size * 2), s.Blocks[0].Style.Face, s.Blocks[0].Style.Bold, s.Blocks[0].Angle)))
            {
                var common = alike.Select(s => s.Scale).Where(s => s >= 0.82).DefaultIfEmpty(1).Min();
                foreach (var story in alike.Where(s => s.Scale > common)) { story.Scale = common; story.Layout = Set(story, common, others, width, ruler) ?? story.Layout; }
            }
            foreach (var story in page.Where(s => s.Blocks[0].Leader)) story.Layout = Dots(story.Blocks[0], page.Where(s => !s.Blocks[0].Leader).SelectMany(s => s.Layout), ruler);
        }

        var forms = new HashSet<object>();
        foreach (var page in changed.GroupBy(s => s.Page))
        {
            ct.ThrowIfCancellationRequested();
            var own = lengths[page.Key];
            layers[page.Key].Take(page.SelectMany(s => s.Pieces).Distinct().ToDictionary(p => p - 1, p => own.GetValueOrDefault(p)), forms);
            if (page.First().Paper is { } paper) Cover(document, document.Pages[page.Key], paper, page.SelectMany(Covers));
            Draw(document.Pages[page.Key], page.SelectMany(s => s.Layout), ruler);
        }
        if (!string.IsNullOrEmpty(note)) document.Info.Keywords = string.IsNullOrEmpty(document.Info.Keywords) ? note : document.Info.Keywords + "; " + note;
        document.Save(target);
        return new Outcome(changed.Count, all - changed.Count, changed.Count(s => s.Scale < 0.75));
    }

    static IEnumerable<(double Left, double Bottom, double Right, double Top)> Covers(Story story) =>
        story.Blocks.SelectMany(b => b.DropCap == null ? b.Lines : b.Lines.Append(b.DropCap)).Where(l => l.Cover != null).Select(l => l.Cover.Value);

    /// <summary>How long each piece is, by page.</summary>
    Dictionary<int, Dictionary<int, double>> Lengths(IEnumerable<int> pages, CancellationToken ct) => PdfFontTolerance.Read(options =>
    {
        using var stream = Shared(_path);
        using var document = Pig.PdfDocument.Open(stream, options);
        var result = new Dictionary<int, Dictionary<int, double>>();
        foreach (var page in pages)
        {
            ct.ThrowIfCancellationRequested();
            result[page] = document.GetPage(page + 1).Letters.GroupBy(l => l.TextSequence).ToDictionary(g => g.Key, g =>
            {
                UglyToad.PdfPig.Core.PdfPoint from = g.First().StartBaseLine, to = g.Last().EndBaseLine;
                return Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));
            });
        }
        return result;
    });

    /// <summary>
    /// A piece also belongs to a text that stays, or is in a form that other pages use without changing it: then its block stays too, and so on until nothing is shared.
    /// </summary>
    static void KeepShared(List<Story> changed, Dictionary<int, PdfTextLayer> layers, Dictionary<int, Dictionary<int, double>> lengths)
    {
        var uses = new Dictionary<object, HashSet<(int Page, int Piece)>>();
        foreach (var (page, layer) in layers)
            foreach (var piece in lengths[page].Keys)
                (uses.TryGetValue(layer.KeyOf(piece - 1), out var places) ? places : uses[layer.KeyOf(piece - 1)] = new()).Add((page, piece));
        while (true)
        {
            var taken = changed.SelectMany(s => s.Pieces.Select(p => (s.Page, p))).ToHashSet();
            if (changed.RemoveAll(s => s.Pieces.Any(p => !uses.TryGetValue(layers[s.Page].KeyOf(p - 1), out var places) || places.Any(u => !taken.Contains(u)))) == 0) return;
        }
    }

    // ---- Laying the text out ----

    /// <summary>How long words are in the fonts of this system.</summary>
    internal sealed class Ruler : IDisposable
    {
        const double Unit = 100;
        readonly XGraphics _graphics = XGraphics.CreateMeasureContext(new XSize(2000, 2000), XGraphicsUnit.Point, XPageDirection.Downwards);
        readonly Dictionary<(PdfFace, bool, bool, double), XFont> _fonts = new();
        readonly Dictionary<(PdfFace, bool, bool, string), double> _widths = new();
        static readonly XPdfFontOptions Options = new(PdfFontEncoding.Unicode);

        public XFont Font(PdfTextStyle style, double size)
        {
            size = Math.Round(size, 1);
            var key = (style.Face, style.Bold, style.Italic, size);
            if (_fonts.TryGetValue(key, out var font)) return font;
            var look = (style.Bold ? XFontStyleEx.Bold : XFontStyleEx.Regular) | (style.Italic ? XFontStyleEx.Italic : XFontStyleEx.Regular);
            return _fonts[key] = new XFont(SystemFonts.Family(style.Face), size, look, Options);
        }

        public double Width(PdfTextStyle style, string text)
        {
            var key = (style.Face, style.Bold, style.Italic, text);
            return _widths.TryGetValue(key, out var width) ? width : _widths[key] = _graphics.MeasureString(text, Font(style, Unit), XStringFormats.Default).Width / Unit;
        }

        public void Dispose() => _graphics.Dispose();
    }

    sealed class NewWord { public readonly List<(string Text, PdfTextStyle Style)> Parts = new(); }

    static List<NewWord> Words(PdfParagraph paragraph, string text)
    {
        var words = new List<NewWord>();
        var style = paragraph.Styles[0];
        NewWord word = null;
        var part = new StringBuilder();
        void ClosePart() { if (part.Length > 0) { if (word == null) words.Add(word = new NewWord()); word.Parts.Add((part.ToString(), style)); part.Clear(); } }
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '⟦' && Mark.Match(text, i) is { Success: true } mark && mark.Index == i)
            {
                ClosePart();
                if (int.TryParse(mark.Groups[1].Value, out var n) && n + 1 < paragraph.Styles.Count) style = paragraph.Styles[n + 1];
                i += mark.Length - 1;
            }
            else if (char.IsWhiteSpace(text[i])) { ClosePart(); word = null; }
            else part.Append(text[i]);
        }
        ClosePart();
        return words;
    }

    /// <summary>The largest letter with which the text has room.</summary>
    static void Fit(Story story, List<PdfTextBlock> others, double pageWidth, Ruler ruler)
    {
        for (var scale = 1.0; scale > Smallest; scale -= 0.02)
            if (Set(story, scale, others, pageWidth, ruler) is { } layout) { story.Scale = scale; story.Layout = layout; return; }
        story.Scale = Smallest;
        story.Layout = Lay(story, Smallest, others, pageWidth, ruler, overflow: true);
    }

    /// <summary>Beyond the ends of the original lines only if it is needed: there can be a frame there.</summary>
    static List<Placed> Set(Story story, double scale, List<PdfTextBlock> others, double pageWidth, Ruler ruler) =>
        (story.Blocks.Any(b => b.Lines.Count > 1) ? Lay(story, scale, others, pageWidth, ruler, tight: true) : null) ?? Lay(story, scale, others, pageWidth, ruler);

    /// <summary>The words in their places, or null when they do not fit.</summary>
    static List<Placed> Lay(Story story, double scale, List<PdfTextBlock> others, double pageWidth, Ruler ruler, bool overflow = false, bool tight = false)
    {
        var placed = new List<Placed>();
        var at = 0;
        var block = story.Blocks[0];
        double size = 0, stretch = 0, leading = 0, baseline = 0, left = 0, right = 0;
        var top = true;

        void Enter(int index)
        {
            at = index;
            block = story.Blocks[at];
            size = block.Size * scale;
            stretch = Stretch(block, ruler) * Math.Max(0.94, scale);
            leading = block.Leading * scale;
            baseline = block.Lines[0].Baseline + (block.Size - size) * 0.7;
            (left, right) = tight && !block.Cell ? (block.Left, block.Right + block.Size * 0.05) : Room(block, others, pageWidth);
            top = true;
        }

        bool Down(double by)
        {
            if (!top) baseline -= by;
            top = false;
            if (baseline >= (block.Cell ? block.Floor : block.Lines[^1].Baseline) - block.Size * 0.12) return true;
            if (at + 1 < story.Blocks.Count) { Enter(at + 1); top = false; return true; }
            return overflow;
        }

        Enter(0);
        for (var p = 0; p < story.Paragraphs.Count; p++)
        {
            var paragraph = story.Paragraphs[p];
            var words = Words(paragraph, story.New[p] ?? paragraph.Text);
            var first = true;
            for (var next = 0; next < words.Count;)
            {
                if (!Down(leading + (first ? paragraph.Gap * scale : 0))) return null;
                if (first && block.IsList && paragraph.Block == block) baseline = Math.Min(baseline, paragraph.Baseline + (block.Size - size) * 0.35);
                var (from, to) = Clear(block, others, baseline, size, Edges(block, baseline, left, right));
                if (first) from += Math.Min(paragraph.Block == block ? Math.Clamp(paragraph.Left - from, 0, paragraph.Indent) : paragraph.Indent, (to - from) / 3); // the column can be narrower there
                first = false;
                var room = to - from;
                double Long(NewWord word) => word.Parts.Sum(part => ruler.Width(part.Style, part.Text)) * size * stretch;
                var space = ruler.Width(block.Style, " ") * size * stretch;

                var line = new List<NewWord>();
                double used = 0;
                while (next < words.Count)
                {
                    var length = Long(words[next]);
                    var with = used + (line.Count > 0 ? space : 0) + length;
                    if (with <= room + 0.01) { line.Add(words[next++]); used = with; continue; }
                    if (block.Align == PdfAlign.Justified && Cut(words[next], room - used - (line.Count > 0 ? space : 0), Long) is { } halves)
                    {
                        line.Add(halves.Head);
                        used += (line.Count > 1 ? space : 0) + Long(halves.Head);
                        words[next] = halves.Tail;
                        break;
                    }
                    if (line.Count > 0) break;
                    // A word longer than the line: smaller letters, or out of it when they can be no smaller
                    if (!overflow) return null;
                    line.Add(words[next++]);
                    used = length;
                }

                var spare = room - used;
                var x = from;
                if (block.Align == PdfAlign.Center) x += spare / 2;
                else if (block.Align == PdfAlign.Right) x += spare;
                else if (block.Align == PdfAlign.Justified && next < words.Count && line.Count > 1 && spare / (line.Count - 1) < size * 0.9) space += spare / (line.Count - 1);
                foreach (var word in line)
                {
                    for (var k = 0; k < word.Parts.Count; k++)
                    {
                        var (text, style) = word.Parts[k];
                        placed.Add(new Placed(block, x, baseline, k == word.Parts.Count - 1 ? text + " " : text, style, size, stretch)); // the space, so that readers do not glue the words
                        x += ruler.Width(style, text) * size * stretch;
                    }
                    x += space;
                }
            }
        }
        return placed;
    }

    /// <summary>Whether a line ends where the dots begin.</summary>
    static bool OnLine(PdfTextLine line, PdfTextLine dots) => !line.Leader && line.Left < dots.Left && Math.Abs(line.Baseline - dots.Baseline) < dots.Size * 0.4;

    /// <summary>Dots as far apart as they were, from the end of what is now before them.</summary>
    static List<Placed> Dots(PdfTextBlock block, IEnumerable<Placed> words, Ruler ruler)
    {
        var line = block.Lines[0];
        var from = words.Where(w => w.Block.Angle == block.Angle && w.X < line.Right && w.Block.Left < line.Left && Math.Abs(w.Baseline - line.Baseline) < line.Size * 0.6)
            .Select(w => w.X + ruler.Width(w.Style, w.Text) * w.Size * w.Stretch).DefaultIfEmpty(line.Left).Max();
        var dot = line.Text.First(c => !char.IsWhiteSpace(c)).ToString();
        var step = (line.Right - line.Left) / Math.Max(1, line.Letters);
        var placed = new List<Placed>();
        for (var x = line.Right - step; x >= from; x -= step) placed.Add(new Placed(block, x, line.Baseline, dot, line.Style, line.Size, 1));
        placed.Reverse();
        return placed;
    }

    static (NewWord Head, NewWord Tail)? Cut(NewWord word, double room, Func<NewWord, double> length)
    {
        if (word.Parts.Count != 1) return null;
        var (text, style) = word.Parts[0];
        foreach (var cut in Enumerable.Reverse(SpanishHyphens.Cuts(text)))
        {
            NewWord head = new(), tail = new();
            head.Parts.Add((text[..cut] + "-", style));
            if (length(head) > room) continue;
            tail.Parts.Add((text[cut..], style));
            return (head, tail);
        }
        return null;
    }

    /// <summary>How narrow the original letters are against the ones that take their place.</summary>
    static double Stretch(PdfTextBlock block, Ruler ruler)
    {
        double original = 0, ours = 0;
        foreach (var line in block.Lines)
            foreach (var (text, style, from, to) in line.Words) { original += to - from; ours += ruler.Width(style, text) * line.Size; }
        return ours <= 0 ? 1 : Math.Clamp(original / ours, 0.55, 1.12);
    }

    /// <summary>From where to where the lines can go: a title or a caption can take some of the empty paper beside it.</summary>
    static (double Left, double Right) Room(PdfTextBlock block, List<PdfTextBlock> others, double pageWidth)
    {
        var (left, right) = block.Cell ? (block.CellLeft, block.CellRight) : (block.Left, block.Right);
        if (block.Narrow || block.Align == PdfAlign.Justified || block.Lines.Count > 3 || block.Angle != 0) return (left, right + block.Size * 0.05);
        double extra = Math.Max((right - left) * (block.Lines.Count == 1 ? 0.3 : 0.12), block.Size), from = Math.Max(block.Size, left - extra), to = Math.Min(pageWidth - block.Size, right + extra);
        if (block.Lines[^1].Ends) to = (block.Lines[^1].Until ?? pageWidth) - block.Size; // over its dots, that give way
        foreach (var other in others)
        {
            if (other == block || other.Angle != 0 || other.Bottom > block.Top || other.Top < (block.Cell ? block.Floor : block.Bottom)) continue;
            if (other.Left >= right - 1) to = Math.Min(to, other.Left - block.Size * 0.6);
            if (other.Right <= left + 1) from = Math.Max(from, other.Right + block.Size * 0.6);
        }
        (from, to) = (Math.Min(from, left), Math.Max(to, right));
        if (block.Align == PdfAlign.Right) return (from, right);
        if (block.Align == PdfAlign.Center) { var side = Math.Min(left - from, to - right); return (left - side, right + side); }
        return (left, to);
    }

    /// <summary>Without touching a quote or a caption set into the text, that lines longer than those of the original would reach.</summary>
    static (double Left, double Right) Clear(PdfTextBlock block, List<PdfTextBlock> others, double baseline, double size, (double Left, double Right) edges)
    {
        var (left, right) = edges;
        foreach (var other in others)
        {
            if (block.Cell && other.Cell) continue; // the rows of a list can be closer than its letters are high
            if (other == block || other.Angle != 0 || block.Angle != 0 || other.Top < baseline - size * 0.2 || other.Bottom > baseline + size * 0.7) continue;
            if (other.Left > block.Left + (block.Right - block.Left) * 0.3 && other.Right > block.Right - size) right = Math.Min(right, other.Left - size * 0.5);
            else if (other.Right < block.Right - (block.Right - block.Left) * 0.3 && other.Left < block.Left + size) left = Math.Max(left, other.Right + size * 0.5);
        }
        return right - left > size * 4 ? (left, right) : edges;
    }

    /// <summary>The lines are shorter beside a picture or a quote: those of the original at that height say it.</summary>
    static (double Left, double Right) Edges(PdfTextBlock block, double baseline, double left, double right)
    {
        if (block.Lines.Count < 5 || block.Align is PdfAlign.Center or PdfAlign.Right) return (left, right);
        var i = block.Lines.IndexOf(block.Lines.MinBy(l => Math.Abs(l.Baseline - baseline)));
        // More than an indent on one side, or the unevenness of the ends on the other; and in several lines together
        double In(int k) => k < 0 || k >= block.Lines.Count ? 0 : block.Lines[k].Left - block.Left;
        var deep = block.Size * 1.5;
        if (block.DropCap == null && In(i) > deep && (In(i - 1) > deep || In(i + 1) > deep)) left = Math.Max(left, Enumerable.Range(i - 1, 3).Where(k => In(k) > deep).Min(k => block.Lines[k].Left)); // not the indent of a paragraph that begins there
        var ends = block.Lines.Skip(Math.Max(0, i - 1)).Take(i == 0 ? 2 : 3).Max(l => l.Right);
        if (ends < block.Right - block.Size * 2.5) right = Math.Min(right, ends + block.Size * 0.2);
        return right - left > block.Size * 4 ? (left, right) : (block.Left, block.Right);
    }

    /// <summary>Puts the clean paper over the lines that are taken out of the picture of a scan, and nowhere else.</summary>
    static void Cover(PdfDocument document, PdfPage page, PdfScanText.Paper paper, IEnumerable<(double Left, double Bottom, double Right, double Top)> covers)
    {
        var picture = new PdfDictionary(document);
        picture.Elements.SetName("/Type", "/XObject");
        picture.Elements.SetName("/Subtype", "/Image");
        picture.Elements.SetInteger("/Width", paper.Width);
        picture.Elements.SetInteger("/Height", paper.Height);
        picture.Elements.SetInteger("/BitsPerComponent", 8);
        picture.Elements.SetName("/ColorSpace", paper.Gray ? "/DeviceGray" : "/DeviceRGB");
        picture.Elements.SetName("/Filter", "/JPXDecode");
        picture.CreateStream(paper.Jpeg2000);
        document.Internals.AddObject(picture);
        var pictures = page.Resources.Elements.GetDictionary("/XObject");
        if (pictures == null) page.Resources.Elements["/XObject"] = pictures = new PdfDictionary(document);
        const string name = "/ScriniumPaper";
        pictures.Elements[name] = picture.Reference;

        var place = new Placement(page);
        string At(double x, double y) { var (u, v) = place.Stored(x, y); return FormattableString.Invariant($"{u:0.###} {v:0.###}"); }
        var content = new StringBuilder("q\n");
        foreach (var c in covers)
            content.Append(At(c.Left, c.Bottom) + " m " + At(c.Right, c.Bottom) + " l " + At(c.Right, c.Top) + " l " + At(c.Left, c.Top) + " l h\n");
        double wide = place.SeenWidth, high = place.SeenHeight;
        var (x0, y0) = place.Stored(0, 0);
        var (x1, y1) = place.Stored(wide, 0);
        var (x2, y2) = place.Stored(0, high);
        content.Append(FormattableString.Invariant($"W n {x1 - x0:0.###} {y1 - y0:0.###} {x2 - x0:0.###} {y2 - y0:0.###} {x0:0.###} {y0:0.###} cm {name} Do\nQ\n"));
        page.Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes(content.ToString()));
    }

    static void Draw(PdfPage page, IEnumerable<Placed> words, Ruler ruler)
    {
        var place = new Placement(page);
        using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
        var height = graphics.PageSize.Height; // what PDFsharp turns the page over with, whatever its boxes say
        foreach (var block in words.GroupBy(w => w.Block))
        {
            var state = graphics.Save();

            var first = block.First();
            var angle = block.Key.Angle * Math.PI / 180;
            var (x, y) = place.Stored(first.X * Math.Cos(angle) - first.Baseline * Math.Sin(angle), first.X * Math.Sin(angle) + first.Baseline * Math.Cos(angle));
            graphics.TranslateTransform(x, height - y);
            if (place.Rotate != 0 || angle != 0) graphics.RotateTransform(-place.Rotate - block.Key.Angle);
            graphics.ScaleTransform(first.Stretch, 1);
            foreach (var word in block)
            {
                var brush = new XSolidBrush(XColor.FromArgb(Byte(word.Style.Red), Byte(word.Style.Green), Byte(word.Style.Blue)));
                graphics.DrawString(word.Text, ruler.Font(word.Style, word.Size), brush, (word.X - first.X) / first.Stretch, first.Baseline - word.Baseline, XStringFormats.BaseLineLeft);
            }
            graphics.Restore(state);
        }
    }

    static int Byte(int thousandths) => (int)Math.Round(thousandths * 0.255);
}
