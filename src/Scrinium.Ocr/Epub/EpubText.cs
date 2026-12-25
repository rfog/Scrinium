using System.Text;
using System.Text.RegularExpressions;
using Scrinium.Search.Scan;

namespace Scrinium.Ocr;

internal enum EpubPiece { Paragraph, Centred, Heading, Note, Caption, Break, Picture, Chapter }

/// <summary>A piece of the running text, in its order.</summary>
internal sealed class EpubBlock
{
    public EpubPiece Kind;

    /// <summary>The lines of a centred piece are kept, each after the other.</summary>
    public string Text = "";

    /// <summary>The page it begins in, from 0.</summary>
    public int Page;

    /// <summary>Of a picture, from 0 to 1 of the page.</summary>
    public PageBox Box;

    /// <summary>Of a chapter: 0, or 1 when it is inside the one before.</summary>
    public int Level;
}

/// <summary>What there is in a page for <see cref="EpubText"/>.</summary>
/// <param name="Pictures">From 0 to 1 of the page.</param>
/// <param name="Kept">The part that is not cut off, from 0 to 1.</param>
internal sealed record EpubSource(int Page, PageReading Reading, PageType Type, double Height, IReadOnlyList<PageBox> Pictures, PageBox Kept);

/// <param name="Read">As it is written in the page, to take it out of the text.</param>
internal sealed record EpubChapter(int Page, string Read, string Title, int Level);

/// <summary>
/// Makes running text of the lines of the pages: which of them go on and which begin a paragraph, the words cut at their end, and out with the headers and the page numbers.
/// Everything is measured against the page and the document themselves, because each scan has its size and its lean.
/// </summary>
internal sealed partial class EpubText
{
    sealed class Line
    {
        public int First, Last;
        public double Left, Top, Right, Bottom;

        /// <summary>1 = as the text.</summary>
        public double Size;
        public string Text;
        public int Column;

        /// <summary>The large letter it begins with, that was read apart.</summary>
        public string Cap = "";
        public double Middle => (Top + Bottom) / 2;
        public double Width => Right - Left;
        public double Height => Bottom - Top;
    }

    /// <summary>Where the lines of a column begin and end.</summary>
    readonly record struct Edges(double Left, double Right, double Height, double Step)
    {
        public double Width => Right - Left;
    }

    readonly IReadOnlyList<EpubSource> _pages;
    readonly IReadOnlyList<EpubChapter> _chapters;
    readonly Func<string, bool> _isWord;
    readonly List<EpubBlock> _blocks = new();
    double[] _kinds;

    /// <summary>The words that are read in one piece anywhere, names included.</summary>
    HashSet<string> _whole;
    double _usualWidth;

    /// <summary>The text being written, that may go on in the next page, and its last line.</summary>
    EpubBlock _open;
    Line _before;
    Edges _beforeEdges;
    int _beforePage = -1;

    EpubText(IReadOnlyList<EpubSource> pages, IReadOnlyList<EpubChapter> chapters, Func<string, bool> isWord) => (_pages, _chapters, _isWord) = (pages, chapters, isWord);

    /// <param name="isWord">Null = there is no dictionary.</param>
    public static List<EpubBlock> Of(IReadOnlyList<EpubSource> pages, IReadOnlyList<EpubChapter> chapters, Func<string, bool> isWord) => new EpubText(pages, chapters, isWord).Make();

    List<EpubBlock> Make()
    {
        var words = _pages.Where(p => p.Reading?.PixelWidth > 0).SelectMany(p => p.Reading.Words.Select(w => (Kind: ChapterFinder.KindOf(w), Height: w.Height / p.Reading.PixelWidth))).ToLookup(w => w.Kind, w => w.Height);
        var usual = Median(words.SelectMany(w => w));
        _kinds = Enumerable.Range(0, 4).Select(k => words[k].Any() ? Median(words[k]) : usual).ToArray();

        _whole = _pages.Where(p => p.Reading != null).SelectMany(p => p.Reading.Words).SelectMany(w => WholeWord().Matches(w.Text).Select(m => m.Value)).ToHashSet();

        var lined = _pages.Select(p => (Page: p, Lines: LinesOf(p))).ToList();
        var titles = new Dictionary<int, List<(EpubChapter Chapter, Line At)>>();
        foreach (var (page, lines) in lined)
            foreach (var chapter in _chapters.Where(c => c.Page == page.Page))
            {
                if (!titles.TryGetValue(page.Page, out var here)) titles[page.Page] = here = new();
                here.Add((chapter, TakeTitle(lines, chapter.Read ?? chapter.Title)));
            }
        RemoveHeaders(lined);
        _usualWidth = Median(lined.Where(p => p.Lines.Count >= 12 && p.Lines.All(l => l.Column == 0)).Select(p => EdgesOf(p.Lines)).Select(e => e.Width));
        foreach (var (page, lines) in lined) Write(page, lines, titles.GetValueOrDefault(page.Page) ?? new());
        foreach (var block in _blocks) block.Text = Tidy(block);
        _blocks.RemoveAll(b => b.Kind is not (EpubPiece.Picture or EpubPiece.Break or EpubPiece.Chapter) && b.Text.Length == 0);
        return _blocks;
    }

    // ---- The lines of a page ----

    /// <summary>In the order they are read, with the page straight and each column after the other; all in fractions of the width of the page.</summary>
    List<Line> LinesOf(EpubSource page)
    {
        if (page.Reading is not { PixelWidth: > 0, Words.Count: > 0 } reading || page.Type is PageType.Blank or PageType.Picture) return new();
        double width = reading.PixelWidth, height = page.Height;
        var lines = new List<Line>();
        foreach (var (first, last) in PageWords.LinesOf(reading))
        {
            var words = reading.Words.GetRange(first, last - first + 1).Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
            if (words.Count == 0) continue;
            var line = new Line
            {
                First = first, Last = last, Left = words.Min(w => w.X) / width, Right = words.Max(w => w.X + w.Width) / width, Top = Median(words.Select(w => w.Y)) / width, Bottom = Median(words.Select(w => w.Y + w.Height)) / width,
                Size = Median(words.Select(w => w.Height / width / Math.Max(1e-6, _kinds[ChapterFinder.KindOf(w)]))), Text = string.Join(" ", words.Select(w => w.Text)),
            };
            double x = (line.Left + line.Right) / 2, y = line.Middle / Math.Max(0.1, height);
            if (x < page.Kept.Left || x > page.Kept.Right || y < page.Kept.Top || y > page.Kept.Bottom) continue;
            // What was read in a photograph is not of the text
            if (page.Pictures.Any(p => x > p.Left && x < p.Right && y > p.Top && y < p.Bottom && WordsIn(reading, p, height) <= 15)) continue;
            lines.Add(line);
        }
        Straighten(lines);
        lines = JoinRows(lines);
        lines = InOrder(lines);
        TakeDropCaps(lines);
        return lines;
    }

    static int WordsIn(PageReading reading, PageBox box, double height) =>
        reading.Words.Where(w => (w.X + w.Width / 2) / reading.PixelWidth is var x && x > box.Left && x < box.Right && (w.Y + w.Height / 2) / reading.PixelWidth / height is var y && y > box.Top && y < box.Bottom).Sum(w => w.Text.Count(c => c == ' ') + 1);

    /// <summary>A page that leans moves the beginning of its lines little by little, which would pass for indents.</summary>
    static void Straighten(List<Line> lines)
    {
        if (lines.Count < 8) return;
        var widest = Median(lines.Select(l => l.Width).OrderDescending().Take(Math.Max(3, lines.Count / 2)));
        var full = lines.Where(l => l.Width > widest * 0.85).ToList();
        if (full.Count < 5) return;
        var slopes = new List<double>();
        for (var i = 0; i < full.Count; i++)
            for (var j = i + 1; j < full.Count; j++)
                if (Math.Abs(full[j].Middle - full[i].Middle) is > 0.05 and var _) slopes.Add((full[j].Left - full[i].Left) / (full[j].Middle - full[i].Middle));
        var slope = Median(slopes);
        if (Math.Abs(slope) > 0.12) return; // it is not a lean
        foreach (var line in lines) { var by = slope * line.Middle; line.Left -= by; line.Right -= by; }
    }

    /// <summary>A line read as two because of a wide gap.</summary>
    static List<Line> JoinRows(List<Line> lines)
    {
        var joined = new List<Line>();
        foreach (var line in lines)
        {
            if (joined.LastOrDefault() is { } last && last.Last + 1 == line.First && Math.Min(last.Bottom, line.Bottom) - Math.Max(last.Top, line.Top) > Math.Min(last.Height, line.Height) * 0.6
                && line.Left - last.Right is var gap && gap > -last.Height && gap < last.Height * 1.8)
            {
                last.Size = last.Width >= line.Width ? last.Size : line.Size;
                (last.Last, last.Right, last.Text) = (line.Last, line.Right, last.Text + " " + line.Text);
            }
            else joined.Add(line);
        }
        return joined;
    }

    static List<Line> InOrder(List<Line> lines)
    {
        var ordered = new List<Line>();
        var columns = 0;
        Cut(lines, 0);
        return ordered;

        void Cut(List<Line> some, int column)
        {
            if (some.Count == 0) return;
            if (some.Count >= 6 && Gutter(some) is { } at)
            {
                Cut(some.Where(l => (l.Left + l.Right) / 2 < at).ToList(), ++columns);
                Cut(some.Where(l => (l.Left + l.Right) / 2 >= at).ToList(), ++columns);
                return;
            }
            // Under a title that goes from side to side there may be columns
            var down = some.OrderBy(l => l.Top).ToList();
            var rows = new List<List<Line>> { new() { down[0] } };
            var bottom = down[0].Bottom;
            foreach (var line in down.Skip(1))
            {
                if (line.Top > bottom + line.Height * 0.15) rows.Add(new());
                rows[^1].Add(line);
                bottom = Math.Max(bottom, line.Bottom);
            }
            if (rows.Count > 1 && rows.Any(r => r.Count > 1 && Side(r)))
            {
                // The rows that have several lines beside each other, together: they are the columns
                var group = new List<Line>();
                bool? beside = null;
                foreach (var row in Blocks(rows))
                {
                    if (beside != row.Columns && group.Count > 0) { Leaf(group, beside == true, column); group = new(); }
                    beside = row.Columns;
                    group.AddRange(row.Lines);
                }
                Leaf(group, beside == true, column);
                return;
            }
            Put(some, column);
        }

        void Leaf(List<Line> some, bool beside, int column) { if (beside && Gutter(some) != null) Cut(some, column); else Put(some, column); }
        void Put(List<Line> some, int column) { foreach (var line in some.OrderBy(l => l.Middle)) { line.Column = column; ordered.Add(line); } }
        static bool Side(List<Line> row) => row.OrderBy(l => l.Left).ToList() is var r && r.Zip(r.Skip(1), (a, b) => b.Left - a.Right).Any(g => g > 0);
    }

    /// <summary>Whether each stretch of the page is of columns; a row alone among those of columns is of them.</summary>
    static IEnumerable<(bool Columns, List<Line> Lines)> Blocks(List<List<Line>> rows)
    {
        double left = rows.SelectMany(r => r).Min(l => l.Left), right = rows.SelectMany(r => r).Max(l => l.Right), middle = (left + right) / 2;
        foreach (var row in rows) yield return (!row.Any(l => l.Left < middle - (right - left) * 0.08 && l.Right > middle + (right - left) * 0.08 && l.Width > (right - left) * 0.55), row);
    }

    /// <summary>A strip from top to bottom with nothing in it and text of a good width at both sides; null = there is none.</summary>
    static double? Gutter(List<Line> lines)
    {
        var tall = Median(lines.Select(l => l.Height));
        var across = lines.OrderBy(l => l.Left).ToList();
        double best = 0, at = 0, right = across[0].Right;
        for (var i = 1; i < across.Count; i++)
        {
            var gap = across[i].Left - right;
            if (gap > best && gap > tall * 0.7)
            {
                List<Line> before = across.Take(i).ToList(), after = across.Skip(i).ToList();
                if (Wide(before) && Wide(after)) (best, at) = (gap, right + gap / 2);
            }
            right = Math.Max(right, across[i].Right);
        }
        return best > 0 ? at : null;
        bool Wide(List<Line> side) => side.Count >= 3 && Median(side.Select(l => l.Width)) > tall * 7;
    }

    /// <summary>The large letter a chapter begins with is read apart: «E» and «n un lugar».</summary>
    static void TakeDropCaps(List<Line> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var cap = lines[i];
            if (cap.Text.Trim() is not { Length: 1 } letter || !char.IsUpper(letter[0]) || cap.Size < 1.7) continue;
            var next = lines.Where(l => l != cap && l.Left >= cap.Left && l.Left - cap.Right < cap.Height && l.Middle > cap.Top - cap.Height * 0.3 && l.Middle < cap.Bottom).MinBy(l => l.Middle);
            if (next == null || next.Text.Length == 0 || !char.IsLetter(next.Text[0])) continue;
            next.Text = letter + next.Text;
            next.Left = cap.Left;
            next.Cap = letter;
            lines.RemoveAt(i--);
        }
    }

    // ---- What is not of the text ----

    [GeneratedRegex(@"^[^\p{L}\p{N}]*(\d[\dOoIl]{0,3}|[ivxlcIVXLC]{1,6})[^\p{L}\p{N}]*$")]
    private static partial Regex PageNumber();

    void RemoveHeaders(List<(EpubSource Page, List<Line> Lines)> pages)
    {
        // The rows at the edges of each page, and what is written over and over in them
        var ends = pages.Select(p => (p.Lines, Top: Rows(p.Lines, false), Bottom: Rows(p.Lines, true))).ToList();
        var usual = ends.SelectMany(p => p.Top.Concat(p.Bottom).SelectMany(r => r).Select(l => NameIn(l.Text)).Where(n => n.Length >= 3).Distinct()).GroupBy(n => n).Where(g => g.Count() >= 3).Select(g => g.Key).ToHashSet();
        foreach (var (lines, top, bottom) in ends)
            foreach (var rows in new[] { top, bottom })
                foreach (var row in rows)
                {
                    if (lines.Count - row.Count < 1 && !row.All(l => PageNumber().IsMatch(l.Text))) break;
                    if (!row.All(l => Letters(l.Text) == 0 && !l.Text.Any(char.IsDigit) || PageNumber().IsMatch(l.Text) || IsUsual(NameIn(l.Text)))) break;
                    lines.RemoveAll(row.Contains);
                }

        bool IsUsual(string name) => name.Length == 0 || usual.Contains(name) || name.Length >= 5 && usual.Any(u => Math.Abs(u.Length - name.Length) <= 2 && ChapterFinder.Alike(u, name));

        static List<List<Line>> Rows(List<Line> lines, bool bottom)
        {
            var rows = new List<List<Line>>();
            foreach (var line in bottom ? lines.OrderByDescending(l => l.Middle) : lines.OrderBy(l => l.Middle))
            {
                if (rows.Count > 0 && Math.Min(rows[^1][0].Bottom, line.Bottom) - Math.Max(rows[^1][0].Top, line.Top) > Math.Min(rows[^1][0].Height, line.Height) * 0.5) { rows[^1].Add(line); continue; }
                if (rows.Count == 2) break;
                rows.Add(new() { line });
            }
            return rows;
        }
    }

    /// <summary>Without the number of the page beside it.</summary>
    static string NameIn(string text) => Regex.Replace(text, @"^\W*\d[\dOoIl]*\W+|\W+\d[\dOoIl]*\W*$", " ") is var name && Letters(name) == 0 ? "" : ChapterFinder.Key(name);

    static readonly char[] Digits = "0123456789".ToCharArray();

    /// <summary>Takes the title of a chapter out of the lines.</summary>
    /// <returns>The line it goes before; null = the first one.</returns>
    static Line TakeTitle(List<Line> lines, string title)
    {
        var key = ChapterFinder.Key(title);
        for (var i = 0; i < Math.Min(lines.Count, 40) && key.Length > 0; i++)
        {
            var one = ChapterFinder.Key(lines[i].Text);
            if (one.Length == 0 || !Has(key, one)) continue;
            // It goes on while there is title left
            int end = i, got = one.Length;
            while (end + 1 < lines.Count && got < key.Length * 0.95 && ChapterFinder.Key(lines[end + 1].Text) is { Length: > 0 } more && (Has(key, more) || Letters(lines[end + 1].Text) == 0)) { got += more.Length; end++; }
            if (got < key.Length * 0.6) continue;
            var next = end + 1 < lines.Count ? lines[end + 1] : null;
            lines.RemoveRange(i, end - i + 1);
            return next ?? new Line();
        }
        return null;

        static bool Has(string title, string part) => Is(title, part) || part.TrimStart(Digits).TrimEnd(Digits) is { Length: > 2 } name && name != part && Is(title, name);
        static bool Is(string title, string part) => title.Contains(part) || part.Length >= 5 && ChapterFinder.Alike(title.Length > part.Length && title.StartsWith(part[..3]) ? title[..part.Length] : title, part);
    }

    // ---- Paragraphs ----

    Edges EdgesOf(List<Line> lines)
    {
        var tall = Median(lines.Select(l => l.Height));
        var text = lines.Where(l => l.Size is > 0.8 and < 1.25).ToList();
        if (text.Count == 0) text = lines;
        var enough = Math.Max(text.Count < 6 ? 1 : 2, text.Count * 0.12);
        double left = text.Select(l => l.Left).Order().First(v => text.Count(l => Math.Abs(l.Left - v) < tall * 0.45) >= enough || v == text.Max(l => l.Left));
        double right = text.Select(l => l.Right).OrderDescending().First(v => text.Count(l => Math.Abs(l.Right - v) < tall * 0.6) >= enough || v == text.Min(l => l.Right));
        left = Median(text.Select(l => l.Left).Where(v => Math.Abs(v - left) < tall * 0.45));
        // A page of dialogue where no line reaches the edge
        if (_usualWidth > 0 && lines.All(l => l.Column == 0) && right - left is var width && width < _usualWidth - tall * 0.5 && width > _usualWidth - tall * 4) left = right - _usualWidth;
        else if (_usualWidth > 0 && lines.All(l => l.Column == 0) && right - left <= _usualWidth - tall * 4 && left + _usualWidth < 1) right = left + _usualWidth;
        var step = Median(text.Zip(text.Skip(1), (a, b) => b.Middle - a.Middle).Where(s => s > tall * 0.6));
        return new Edges(left, Math.Max(right, left + tall), tall, step > 0 ? step : tall * 1.5);
    }

    [GeneratedRegex(@"([ .·…_•,\-]{4,}|\s)\d{1,3}\W?$")]
    private static partial Regex EndsInPage();

    [GeneratedRegex(@"^\s*(\(?\d{1,3}\)|\d{1,3}[ .]|\*|\([\*a-z]\))")]
    private static partial Regex NoteMark();

    void Write(EpubSource page, List<Line> lines, List<(EpubChapter Chapter, Line At)> titles)
    {
        var pictures = page.Pictures.OrderBy(p => p.Top).ToList();
        foreach (var (chapter, at) in titles.Where(t => t.At == null)) Begin(chapter, page);
        titles = titles.Where(t => t.At != null).ToList();
        if (page.Type == PageType.Picture) { Add(EpubPiece.Picture, page.Page, "").Box = PageBox.Whole; foreach (var (chapter, _) in titles) Begin(chapter, page); return; }
        var edges = lines.GroupBy(l => l.Column).ToDictionary(g => g.Key, g => EdgesOf(g.ToList()));
        // A cover or a title page: each line is on its own. The last page of a chapter also has few, but it goes on from the one before or ends as a sentence
        var few = lines.Count > 0 && titles.Count == 0 && !MidSentence(_before, lines[0]) && !lines[^1].Text.TrimEnd().EndsWith('.') && lines.Sum(l => l.Text.Count(c => c == ' ') + 1) < 45 && lines.Count(l => l.Width > _usualWidth * 0.9) < 3;
        var list = lines.Count >= 5 && lines.Count(l => EndsInPage().IsMatch(l.Text)) > lines.Count * 0.4;
        var notes = NotesOf(lines, edges);
        var cut = PageWords.TokensOf(page.Reading ?? new(), _isWord).Where(t => t.Rest >= 0).ToDictionary(t => t.Rest, t => t.Hyphen);

        Line before = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            foreach (var title in titles.Where(t => t.At == line).ToList()) { Begin(title.Chapter, page); titles.Remove(title); }
            foreach (var picture in pictures.Where(p => Above(p, line, page.Height)).ToList()) { Add(EpubPiece.Picture, page.Page, "").Box = picture; pictures.Remove(picture); before = null; }
            var of = edges[line.Column];
            if (Letters(line.Text) == 0 && !line.Text.Any(char.IsDigit))
            {
                // Three asterisks between two scenes; else, a stain or an ornament
                if (Centred(line, of) && line.Text.Any(c => c is '*' or '•' or '★')) { Add(EpubPiece.Break, page.Page, ""); Close(); }
                continue;
            }
            var under = _blocks.LastOrDefault() is { Kind: EpubPiece.Picture or EpubPiece.Caption } last && last.Page == page.Page && _open == null | last.Kind == EpubPiece.Picture && IsCaption(line, page);
            var kind = i >= notes ? EpubPiece.Note : under ? EpubPiece.Caption
                : !few && !list && (line.Size > 1.3 && Letters(line.Text) is >= 2 and <= 90 || IsSection(line, of, i + 1 < lines.Count ? lines[i + 1] : null)) && !MidSentence(_before, line) ? EpubPiece.Heading
                : few || Centred(line, of) ? EpubPiece.Centred : EpubPiece.Paragraph;
            var goesOn = kind switch
            {
                EpubPiece.Paragraph => !list && GoesOn(line, of, page.Page),
                EpubPiece.Centred => before != null && _blocks[^1].Kind == kind,
                EpubPiece.Heading => before != null && _blocks[^1].Kind == kind && line.Top - before.Bottom < line.Height * 1.2 && Math.Abs(line.Size / before.Size - 1) < 0.2,
                _ => before != null && _blocks[^1].Kind == kind && !(kind == EpubPiece.Note && NoteMark().IsMatch(line.Text)),
            };
            if (kind == EpubPiece.Paragraph)
            {
                if (!goesOn) _open = Add(kind, page.Page, "");
                Append(_open, page.Reading, line, cut);
                (_before, _beforeEdges, _beforePage) = (line, of, page.Page);
            }
            else
            {
                if (kind is EpubPiece.Heading) Close();
                if (kind is EpubPiece.Centred && (few || !MidSentence(_before, null))) Close();
                var block = goesOn ? _blocks[^1] : Add(kind, page.Page, "");
                if (kind == EpubPiece.Centred && block.Text.Length > 0) block.Text += "\n" + TextOf(page.Reading, line);
                else Append(block, page.Reading, line, cut);
            }
            before = line;
        }
        foreach (var picture in pictures) Add(EpubPiece.Picture, page.Page, "").Box = picture;
        foreach (var (chapter, _) in titles) Begin(chapter, page);
    }

    void Close() => (_open, _before) = (null, null);

    EpubBlock Add(EpubPiece kind, int page, string text)
    {
        var block = new EpubBlock { Kind = kind, Page = page, Text = text };
        _blocks.Add(block);
        return block;
    }

    void Begin(EpubChapter chapter, EpubSource page)
    {
        Close();
        Add(EpubPiece.Chapter, page.Page, chapter.Title).Level = chapter.Level;
    }

    /// <summary>A line that follows the one before in the same paragraph, although it is in another column or in another page.</summary>
    bool GoesOn(Line line, Edges of, int page)
    {
        if (_open == null || _before is not { } before) return false;
        if (MidSentence(before, line)) return true;
        var isShort = before.Right < _beforeEdges.Right - Math.Max(_beforeEdges.Height * 1.2, _beforeEdges.Width * 0.03);
        // No paragraph ends with a comma at the very edge
        if (!isShort && before.Width > _beforeEdges.Width * 0.6 && before.Text.TrimEnd() is { Length: > 0 } last && (char.IsLetter(last[^1]) || last[^1] == ',') && line.Text.Length > 0 && !IsDash(line.Text.TrimStart()[0])) return true;
        var indented = line.Left - of.Left > of.Height * 0.6 && line.Left - of.Left < of.Width * 0.3;
        if (indented || Math.Abs(line.Size / Math.Max(0.1, before.Size) - 1) > 0.3) return false;
        var ends = EndsSentence(before.Text);
        if (ends && isShort) return false;
        var follows = _beforePage == page && before.Column == line.Column;
        return !follows || line.Middle - before.Middle < of.Step * 1.45 || !ends;
    }

    /// <param name="line">Null = whatever comes.</param>
    static bool MidSentence(Line before, Line line)
    {
        if (before == null) return false;
        var end = before.Text.TrimEnd();
        if (end.Length == 0) return false;
        if (line == null) return !EndsSentence(end);
        var start = line.Text.TrimStart();
        // «Back-» «Cup»: the word goes on, although it is a name
        if (end.Length > 1 && PageWords.IsHyphen(end[^1]) && char.IsLetter(end[^2]) && start.Length > 0 && char.IsLetter(start[0])) return true;
        if (Unfinished().IsMatch(end) && start.Length > 0 && !IsDash(start[0])) return true;
        return start.Length > 0 && char.IsLower(start[0]) && (char.IsLetterOrDigit(end[^1]) || end[^1] == ',' || end[^1] == ';' || PageWords.IsHyphen(end[^1]));
    }

    static bool IsDash(char c) => c is '—' or '–' || PageWords.IsHyphen(c);

    [GeneratedRegex(@"(^|\s)(de|del|la|las|el|los|al|en|y|e|con|por|para|que|un|una|su|sus|se|como|entre|sobre|the|of|and|to|in|a|an|with|for)$")]
    private static partial Regex Unfinished();

    static bool EndsSentence(string text) => text.TrimEnd() is { Length: > 0 } t && (t[^1] is '.' or '!' or '?' or '…' or ':' or '»' or '"' or '”' or ')' or '—');

    static bool Centred(Line line, Edges of) =>
        line.Width < of.Width * 0.7 && line.Left - of.Left > of.Height * 2.5 && Math.Abs((line.Left + line.Right) / 2 - (of.Left + of.Right) / 2) < of.Width * 0.06;

    /// <summary>The name of a section in capitals as large as the text, alone in its line.</summary>
    bool IsSection(Line line, Edges of, Line next) =>
        Letters(line.Text) >= 6 && !line.Text.Any(char.IsLower) && line.Text.Count(char.IsDigit) < 5 && line.Width < of.Width * 0.92 && (_before == null || EndsSentence(_before.Text)) && next != null && next.Text.Any(char.IsLower) && char.IsLetter(line.Text.TrimStart('¿', '¡', '«', ' ')[0]);

    /// <summary>The picture goes before this line: it is beside or over it, and in its column.</summary>
    static bool Above(PageBox picture, Line line, double height) =>
        (picture.Top + picture.Bottom) / 2 * height < line.Middle && Math.Min(picture.Right, line.Right) - Math.Max(picture.Left, line.Left) > -0.02;

    /// <summary>Small letters right under the picture.</summary>
    static bool IsCaption(Line line, EpubSource page) =>
        line.Size < 0.92 && page.Pictures.Any(p => line.Top - p.Bottom * page.Height is > -0.03 and < 0.06 && line.Left > p.Left - 0.05 && line.Right < p.Right + 0.05);

    /// <summary>The first line of the notes at the foot of the page, that are smaller.</summary>
    static int NotesOf(List<Line> lines, Dictionary<int, Edges> edges)
    {
        if (lines.Count < 6 || edges.Count > 1) return int.MaxValue;
        var at = lines.Count;
        while (at > 0 && lines[at - 1].Size < 0.9) at--;
        // A page all in small letters has none, and one line alone may be read small for having no tall letters
        if (at == lines.Count || at < lines.Count * 0.3) return int.MaxValue;
        var gap = at > 0 && lines[at].Middle - lines[at - 1].Middle > edges.Values.First().Step * 1.15;
        return NoteMark().IsMatch(lines[at].Text) || gap && lines.Count - at >= 2 ? at : int.MaxValue;
    }

    // ---- Words ----

    [GeneratedRegex(@"\p{L}+(-\p{L}+)?(?![\p{L}-])")]
    private static partial Regex WholeWord();

    static string TextOf(PageReading reading, Line line) => line.Cap + string.Join(" ", reading.Words.GetRange(line.First, line.Last - line.First + 1).Select(w => w.Text.Trim()).Where(t => t.Length > 0));

    /// <param name="cut">The places of the words that are the end of the one before, and whether it has a hyphen.</param>
    void Append(EpubBlock block, PageReading reading, Line line, Dictionary<int, bool> cut)
    {
        var text = TextOf(reading, line);
        var before = block.Text.TrimEnd();
        if (before.Length == 0) { block.Text = text; return; }
        if (text.Length == 0) return;
        if (PageWords.IsHyphen(before[^1]) && before.Length > 1 && char.IsLetter(before[^2]) && char.IsLetter(text[0]))
        {
            string first = Regex.Match(before[..^1], @"\p{L}+$").Value, second = Regex.Match(text, @"^\p{L}+").Value;
            // «franco-alemán» is not cut, although it is at the end of a line
            var compound = !_whole.Contains(first + second) && (_whole.Contains(first + "-" + second) || _isWord != null && !_isWord(first + second) && first.Length > 3 && second.Length > 3 && _isWord(first) && _isWord(second));
            if (char.IsLower(text[0]) || !first.Any(char.IsLower)) { block.Text = (compound ? before : before[..^1]) + text; return; }
            // «cue-» «Ilo», «cono-» «Cido»: a small letter that was read as a capital
            foreach (var small in new[] { char.ToLowerInvariant(second[0]) + second[1..], 'l' + second[1..] })
                if (_isWord != null && first.Length > 1 && second[1..].All(char.IsLower) && !_isWord(second) && _isWord(first + small)) { block.Text = before[..^1] + small + text[second.Length..]; return; }
            block.Text = before + text;
            return;
        }
        if (cut.TryGetValue(line.First, out var hyphen) && !hyphen && char.IsLetter(before[^1])) { block.Text = before + text; return; }
        block.Text = before + " " + text;
    }

    [GeneratedRegex(@"^[-–—‑][-–—‑\s]{0,7}(?=[\p{L}¡¿«""“])")]
    private static partial Regex Dash();

    [GeneratedRegex(@"(?<=\S)\s*(\.\s?|·\s?|_|•\s?){5,}\s*(?=\S*$)")]
    private static partial Regex Leader();

    /// <summary>«Capítulo ll»: the ones read as another letter.</summary>
    [GeneratedRegex(@"^(cap[ií]tulo\s+|parte\s+|libro\s+)([Il1]*[Il][Il1]*)(?=[\s.:]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterNumber();

    static string Tidy(EpubBlock block)
    {
        if (block.Kind == EpubPiece.Chapter) return ChapterNumber().Replace(block.Text.Trim(), m => m.Groups[1].Value + new string('I', m.Groups[2].Length));
        var text = string.Join("\n", block.Text.Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0));
        text = Regex.Replace(Regex.Replace(text, @"([¡¿«(])\s+", "$1"), @"(?<=[\p{L}\p{N}])\s+([;:,.!?»)])(?!\.)", "$1");
        text = Leader().Replace(text, " … ");
        return block.Kind == EpubPiece.Paragraph ? Dash().Replace(text, "—") : text;
    }

    static int Letters(string text) => text.Count(char.IsLetter);
    static double Median(IEnumerable<double> values) { var all = values.Order().ToList(); return all.Count == 0 ? 0 : all[all.Count / 2]; }
}
