using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Scrinium.Search.Extraction;

internal enum PdfFace { Sans, Serif, Mono }

internal enum PdfAlign { Left, Center, Right, Justified }

/// <summary>How a stretch of text looks. The colour goes in thousandths, so that equal ones compare equal.</summary>
internal readonly record struct PdfTextStyle(PdfFace Face, bool Bold, bool Italic, int Red, int Green, int Blue);

internal sealed class PdfTextLine
{
    public double Left, Right, Baseline, Size;
    public PdfTextStyle Style;
    public int Order;            // where it comes in the page's content
    public bool Leader;          // the dots from a title to its page
    public bool Ends;            // dots follow it: the title of an index, whole
    public double? Until;        // where the number after those dots begins, when they are in a picture
    public bool Bullet;          // it hangs from a mark of a symbol font, that stays where it is
    public readonly List<(string Text, PdfTextStyle Style, double Left, double Right)> Words = new();
    public readonly HashSet<int> Pieces = new();
    public int Letters;
    public (double Left, double Bottom, double Right, double Top)? Cover; // in a scan, what is painted over to take the line out
    public string Text => string.Join(" ", Words.Select(w => w.Text));
}

/// <summary>A paragraph: its text with a mark ⟦n⟧ wherever the style changes, and those styles.</summary>
internal sealed class PdfParagraph
{
    public string Text;
    public readonly List<PdfTextStyle> Styles = new();
    public double Indent;        // of its first line
    public double Gap;           // over it, besides the usual distance between lines
    public double Baseline, Left; // of its first line
    public PdfTextBlock Block;   // where it begins
    /// <summary>The style at the start, the one after ⟦0⟧, the one after ⟦1⟧…</summary>
    public string Plain => Regex.Replace(Text, "⟦\\d+⟧", "");
}

/// <summary>Lines of text one under another that look the same: a column, a title, a caption.</summary>
internal sealed class PdfTextBlock
{
    public readonly List<PdfTextLine> Lines = new();
    public readonly List<PdfParagraph> Paragraphs = new();
    public double Left, Right, Size, Leading;
    /// <summary>Degrees anticlockwise its lines go up. All the places here are along them: the page turned back that much around its corner.</summary>
    public double Angle;
    public PdfAlign Align;
    public PdfTextStyle Style;
    /// <summary>The capital several lines high it begins with, now part of its first word.</summary>
    public PdfTextLine DropCap;
    /// <summary>The next column of the same text: the last paragraph here goes on there.</summary>
    public PdfTextBlock Next;
    public PdfTextBlock Previous;
    /// <summary>Of a table: it goes with what is beside it, and not on with what is under it.</summary>
    public bool Cell;
    public PdfAlign CellAlign;
    /// <summary>The column of a cell, and the lowest line of its row.</summary>
    public double CellLeft, CellRight, Floor;
    public bool Narrow;
    public bool Leader => Lines.Count == 1 && Lines[0].Leader;

    /// <summary>Entries one under another, and not a text: each keeps its height, beside what goes with it.</summary>
    public bool IsList => Paragraphs.Count > 2 && Lines.Count < Paragraphs.Count * 1.6;

    public double Top => Lines[0].Baseline + Lines[0].Size * 0.8;
    public double Bottom => Lines[^1].Baseline - Lines[^1].Size * 0.25;
    public int Order => Lines.Min(l => l.Order);
    public IEnumerable<int> Pieces => Lines.Concat(DropCap == null ? Array.Empty<PdfTextLine>() : new[] { DropCap }).SelectMany(l => l.Pieces);
}

/// <summary>
/// The text that is seen in a page of a PDF, as blocks that can be rewritten: which letters make a line, which lines a column and where each paragraph begins. Text
/// that is turned (a credit up the edge, a tilted card) is read along its own direction. Marks of symbol fonts and text without ink are left out.
/// </summary>
internal static partial class PdfTextBlocks
{
    static readonly Regex SymbolFont = new("dingbat|wingding|webding|symbol|bullet|icon|awesome|glyphs", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex EndOfSentence = new(@"[.!?…:][»”""’')\]]*$", RegexOptions.Compiled);
    static readonly Regex Item = new(@"^(?:[•·▪■●◦‣►▶*–—-]|\d{1,3}[.)]|[a-zA-Z][.)])(?:\s|$)", RegexOptions.Compiled);

    /// <param name="faceOf">The kind of a font, by its name in the PDF.</param>
    /// <param name="boldOf">Whether it is a heavy one, by its name.</param>
    public static List<PdfTextBlock> Of(Page page, Func<string, PdfFace> faceOf, Func<string, bool> boldOf)
    {
        var blocks = new List<PdfTextBlock>();
        foreach (var turned in Glyphs(page, faceOf, boldOf).GroupBy(g => g.Angle)) blocks.AddRange(Of(turned.ToList(), turned.Key, turned.Key == 0 ? Dots(page) : new()));
        return blocks.OrderBy(b => b.Order).ToList();
    }

    static List<PdfTextBlock> Of(List<Glyph> glyphs, double angle, List<PdfRectangle> dots)
    {
        var lines = Lines(glyphs);
        foreach (var dot in dots)
            foreach (var line in lines)
                if (dot.Height > line.Size * 0.15 && dot.Height < line.Size * 0.6 && dot.Right <= line.Left && dot.Right > line.Left - line.Size * 3
                    && (dot.Top + dot.Bottom) / 2 - line.Baseline is var up && up > line.Size * 0.1 && up < line.Size * 0.6) line.Bullet = true;
        return FromLines(lines, angle);
    }

    /// <summary>What can be the mark of a list, drawn: small, and as wide as it is high.</summary>
    static List<PdfRectangle> Dots(Page page) => page.Paths.Where(p => !p.IsClipping && (p.IsFilled || p.IsStroked)).Select(p => p.GetBoundingRectangle()).OfType<PdfRectangle>()
        .Where(r => r.Height is > 1 and < 15 && r.Width > r.Height * 0.8 && r.Width < r.Height * 1.25).ToList();

    /// <param name="even">Called with the lines of each block, before its paragraphs are told, to settle how they look.</param>
    /// <param name="farthest">The most between two lines of a text, against the size of its letters.</param>
    public static List<PdfTextBlock> FromLines(List<PdfTextLine> lines, double angle = 0, Action<List<PdfTextLine>> even = null, double farthest = 2.1)
    {
        var leaders = lines.Where(l => l.Leader).ToList();
        lines = lines.Where(l => !l.Leader).ToList();
        var caps = lines.Where(l => l.Letters <= 2 && l.Text.Length <= 3 && l.Text.Any(char.IsUpper)).ToList();
        var blocks = Stack(lines, farthest);
        TakeDropCaps(blocks, caps);
        if (even != null) foreach (var block in blocks) even(block.Lines);
        blocks = Cells(blocks);
        foreach (var leader in leaders) { var own = new PdfTextBlock(); own.Lines.Add(leader); blocks.Add(own); }
        foreach (var block in blocks) { block.Angle = angle; Measure(block); if (block.Cell) block.Align = block.CellAlign; Paragraphs(block); }
        blocks = blocks.OrderBy(b => b.Order).ToList();
        Chain(blocks);
        return blocks;
    }

    // ---- Lines ----

    sealed record Glyph(string Value, double X, double Y, double EndX, double Size, int Piece, int Order, double Angle, bool Symbol, PdfTextStyle Style);

    /// <summary>The letters that are seen, each in the page turned so that its line is level.</summary>
    static IEnumerable<Glyph> Glyphs(Page page, Func<string, PdfFace> faceOf, Func<string, bool> boldOf)
    {
        var styles = new Dictionary<(string, int, int, int), PdfTextStyle>();
        double angle = 0, cos = 1, sin = 0;
        var order = 0;
        foreach (var letter in page.Letters)
        {
            order++;
            if (letter.RenderingMode is TextRenderingMode.Neither or TextRenderingMode.NeitherClip || letter.PointSize < 1) continue;
            PdfPoint from = letter.StartBaseLine, to = letter.EndBaseLine;
            double x = to.X - from.X, y = to.Y - from.Y;
            if (x * x + y * y > 0.01)
            {
                // Halves of a degree: the letters of one line do not measure exactly the same
                var now = Math.Round(Math.Atan2(y, x) * 360 / Math.PI) / 2;
                if (now == -180) now = 180;
                if (Math.Abs(now - angle) > 0.5 || now == 0) (angle, cos, sin) = (now, Math.Cos(now * Math.PI / 180), Math.Sin(now * Math.PI / 180));
            }
            var (r, g, b) = Colour(letter.Color);
            var name = letter.FontName ?? "";
            if (!styles.TryGetValue((name, r, g, b), out var style))
                styles[(name, r, g, b)] = style = new PdfTextStyle(faceOf(name), letter.FontDetails.IsBold || boldOf(name), letter.FontDetails.IsItalic || ItalicName.IsMatch(name), r, g, b);
            yield return new Glyph(letter.Value, from.X * cos + from.Y * sin, from.Y * cos - from.X * sin, to.X * cos + to.Y * sin, letter.PointSize, letter.TextSequence, order, angle, SymbolFont.IsMatch(name), style);
        }
    }

    sealed class Run
    {
        public readonly List<Glyph> Letters = new();
        public double Left, Right, Baseline, Size;
        public int Order;
    }

    static List<PdfTextLine> Lines(List<Glyph> glyphs)
    {
        var runs = new List<Run>();
        var symbols = new List<Glyph>();
        var seen = new Dictionary<(string, int, int), Glyph>();
        var twins = new Dictionary<int, HashSet<int>>();
        Run run = null;
        foreach (var letter in glyphs)
        {
            if (letter.Symbol) { symbols.Add(letter); run = null; continue; }
            var blank = string.IsNullOrWhiteSpace(letter.Value);
            if (!blank && Twin(seen, letter) is { } twin)
            {
                // Written twice, a little apart, to look bold or to have a shadow
                if (twin.Piece != letter.Piece) (twins.TryGetValue(twin.Piece, out var others) ? others : twins[twin.Piece] = new()).Add(letter.Piece);
                continue;
            }
            var size = letter.Size;
            if (run != null)
            {
                var small = Math.Min(size, run.Size);
                var across = Math.Abs(letter.Y - run.Baseline);
                // A note number is smaller and higher
                var sameLine = across < small * 0.2 || size < run.Size * 0.8 && across < run.Size * 0.55;
                // A gap with no space in it is between two texts, sooner than between two words
                var most = string.IsNullOrWhiteSpace(run.Letters[^1].Value) ? 1 : 0.55;
                if (!sameLine || letter.X < run.Right - small * 0.6 || letter.X > run.Right + Math.Max(size, run.Size) * most || size > run.Size * 1.8) run = null;
            }
            if (run == null)
            {
                if (blank) continue;
                runs.Add(run = new Run { Left = letter.X, Right = letter.X, Baseline = letter.Y, Size = size, Order = letter.Order });
            }
            run.Letters.Add(letter);
            run.Right = Math.Max(run.Right, letter.EndX);
            if (!blank && size > run.Size) { run.Size = size; run.Baseline = letter.Y; }
        }

        // Pieces of one line that were not written one after another
        var joined = new List<Run>();
        foreach (var next in runs.OrderByDescending(r => Math.Round(r.Baseline)).ThenBy(r => r.Left))
        {
            var before = joined.LastOrDefault(r => Math.Abs(r.Baseline - next.Baseline) < Math.Min(r.Size, next.Size) * 0.2 && Ratio(r.Size, next.Size) < 1.4
                && next.Left > r.Right - r.Size * 0.3 && next.Left < r.Right + Math.Min(r.Size, next.Size) * 0.5);
            if (before == null) { joined.Add(next); continue; }
            before.Letters.AddRange(next.Letters);
            before.Right = Math.Max(before.Right, next.Right);
            before.Order = Math.Min(before.Order, next.Order);
        }

        Loose(joined);

        var lines = new List<PdfTextLine>();
        foreach (var (one, leader) in joined.SelectMany(Leaders))
        {
            var line = LineOf(one);
            if (line == null) continue;
            if (leader && lines.Count > 0 && Math.Abs(lines[^1].Baseline - line.Baseline) < 0.1 && lines[^1].Right <= line.Left + 1) lines[^1].Ends = true;
            line.Leader = leader;
            foreach (var piece in line.Pieces.ToList()) if (twins.TryGetValue(piece, out var others)) line.Pieces.UnionWith(others);
            line.Bullet = symbols.Any(s => Math.Abs(s.Y - line.Baseline) < line.Size * 0.5 && s.EndX <= line.Left + 1 && s.EndX > line.Left - line.Size * 3);
            lines.Add(line);
        }
        // A mark or a number of a list in a normal font, but written apart from its text
        foreach (var mark in lines.Where(l => !l.Leader && l.Words.Count == 1 && Item.IsMatch(l.Text)))
            foreach (var line in lines)
                if (line != mark && Math.Abs(line.Baseline - mark.Baseline) < line.Size * 0.3 && line.Left >= mark.Right && line.Left < mark.Right + line.Size * 3) line.Bullet = true;
        return lines;
    }

    /// <summary>
    /// A justified line with few words has wide gaps, but begins and ends where the one over or under it does, that has none: its pieces are one line.
    /// </summary>
    static void Loose(List<Run> runs)
    {
        for (var again = true; again;)
        {
            again = false;
            foreach (var row in runs.GroupBy(r => Math.Round(r.Baseline)).Where(g => g.Count() > 1).ToList())
            {
                var pieces = row.OrderBy(r => r.Left).ToList();
                foreach (var whole in runs.Where(r => r.Right - r.Left > r.Size * 10 && Math.Abs(r.Baseline - row.Key) is var down && down > r.Size * 0.8 && down < r.Size * 2.2).ToList())
                {
                    var edge = whole.Size * 0.6;
                    var parts = pieces.Where(p => p.Left > whole.Left - edge && p.Right < whole.Right + edge).ToList();
                    if (parts.Count < 2 || parts.Any(p => Ratio(p.Size, whole.Size) > 1.1)) continue;
                    // The first line of a paragraph can begin later, and the last one end before
                    bool starts = Math.Abs(parts[0].Left - whole.Left) < edge, ends = Math.Abs(parts[^1].Right - whole.Right) < edge;
                    if (!starts && !ends || parts.Zip(parts.Skip(1), (a, b) => b.Left - a.Right).Any(gap => gap > whole.Size * (starts && ends ? 3 : 1.7))) continue;
                    // Where other lines have pieces that begin in the same places, there are columns under a wide line. One alone can be by chance
                    var matches = parts.Skip(1).Select(p => runs.Where(r => Math.Abs(r.Left - p.Left) < whole.Size * 0.3 && Math.Abs(r.Baseline - p.Baseline) is var far && far > whole.Size * 0.8 && far < whole.Size * 5)
                        .Select(r => Math.Round(r.Baseline)).Distinct().Count()).ToList();
                    if (matches.Any(m => m > 1) || matches.All(m => m > 0)) continue;
                    foreach (var part in parts.Skip(1))
                    {
                        parts[0].Letters.AddRange(part.Letters);
                        parts[0].Order = Math.Min(parts[0].Order, part.Order);
                        runs.Remove(part);
                    }
                    parts[0].Right = parts[^1].Right;
                    again = true;
                    break;
                }
            }
        }
    }

    /// <summary>A line of an index in its parts: the title, the dots and the page.</summary>
    static IEnumerable<(Run Part, bool Leader)> Leaders(Run run)
    {
        static bool Dot(Glyph g) => g.Value is "." or "·" or "…" or "_";
        var letters = run.Letters;
        var from = 0;
        for (var i = 0; i < letters.Count; i++)
        {
            if (!Dot(letters[i])) continue;
            int end = i, dots = 1;
            for (var k = i + 1; k < letters.Count && (Dot(letters[k]) || string.IsNullOrWhiteSpace(letters[k].Value)); k++) if (Dot(letters[k])) { dots++; end = k; }
            if (dots >= 6)
            {
                if (from < i) yield return (Part(from, i), false);
                yield return (Part(i, end + 1), true);
                from = end + 1;
            }
            i = end;
        }
        if (from == 0) yield return (run, false);
        else if (from < letters.Count) yield return (Part(from, letters.Count), false);

        Run Part(int first, int last)
        {
            var part = new Run { Baseline = run.Baseline };
            part.Letters.AddRange(letters.Skip(first).Take(last - first).SkipWhile(g => string.IsNullOrWhiteSpace(g.Value)));
            if (part.Letters.Count == 0) part.Letters.Add(letters[first]);
            part.Left = part.Letters[0].X;
            part.Right = part.Letters.Max(g => g.EndX);
            part.Size = part.Letters.Max(g => g.Size);
            part.Order = part.Letters.Min(g => g.Order);
            return part;
        }
    }

    static readonly Regex ItalicName = new("ital|obliq|slanted|[-,]it$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static double Ratio(double a, double b) => Math.Max(a, b) / Math.Max(0.1, Math.Min(a, b));

    static Glyph Twin(Dictionary<(string, int, int), Glyph> seen, Glyph letter)
    {
        int x = (int)Math.Floor(letter.X / 2), y = (int)Math.Floor(letter.Y / 2);
        for (var i = -1; i <= 1; i++)
            for (var k = -1; k <= 1; k++)
                if (seen.TryGetValue((letter.Value, x + i, y + k), out var other) && Ratio(other.Size, letter.Size) < 1.1
                    && Math.Abs(other.X - letter.X) < letter.Size * 0.12 && Math.Abs(other.Y - letter.Y) < letter.Size * 0.12) return other;
        seen[(letter.Value, x, y)] = letter;
        return null;
    }

    static (int, int, int) Colour(UglyToad.PdfPig.Graphics.Colors.IColor colour)
    {
        try
        {
            if (colour == null) return default;
            var (r, g, b) = colour.ToRGBValues();
            static int Part(double v) => (int)Math.Round(Math.Clamp(double.IsFinite(v) ? v : 0, 0, 1) * 1000);
            return (Part(r), Part(g), Part(b));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException) { return default; } // a pattern has no colour of its own
    }

    static PdfTextLine LineOf(Run run)
    {
        var letters = run.Letters;
        // Letters set apart on purpose («S O M M A I R E») are not words of one letter
        var gaps = new List<double>();
        for (var i = 1; i < letters.Count; i++) if (!string.IsNullOrWhiteSpace(letters[i].Value) && !string.IsNullOrWhiteSpace(letters[i - 1].Value)) gaps.Add(letters[i].X - letters[i - 1].EndX);
        gaps.Sort();
        var usual = gaps.Count == 0 ? 0 : Math.Max(0, gaps[gaps.Count / 2]);
        // Without a single space, the words are only told by the gaps, that can be small in a title
        var least = letters.Any(l => string.IsNullOrWhiteSpace(l.Value)) ? 0.18 : 0.08;

        var line = new PdfTextLine { Left = run.Left, Right = run.Left, Baseline = run.Baseline, Size = run.Size, Order = run.Order };
        var word = new StringBuilder();
        double from = 0, end = 0;
        var space = false;
        Glyph before = null;
        PdfTextStyle style = default;
        var weight = new Dictionary<PdfTextStyle, int>();
        var sizes = new Dictionary<double, int>();

        void Close()
        {
            var text = word.ToString().Replace("\u00AD", "").Trim();
            if (text.Length > 0) line.Words.Add((text, style, from, end));
            word.Clear();
        }

        foreach (var letter in letters)
        {
            line.Pieces.Add(letter.Piece);
            if (string.IsNullOrWhiteSpace(letter.Value)) { space = true; continue; }
            var now = letter.Style;
            if (before != null)
            {
                var gap = letter.X - before.EndX;
                // InDesign puts a space without width after some ligatures
                if (space ? gap > usual + run.Size * 0.06 : gap > usual + run.Size * least) Close();
            }
            if (word.Length == 0) { from = letter.X; style = now; }
            foreach (var c in letter.Value) word.Append(c is >= '\uFB00' and <= '\uFB06' ? c.ToString().Normalize(NormalizationForm.FormKC) : c.ToString());
            end = letter.EndX;
            line.Right = Math.Max(line.Right, end);
            line.Letters++;
            weight[now] = weight.GetValueOrDefault(now) + 1;
            var points = Math.Round(letter.Size, 1);
            sizes[points] = sizes.GetValueOrDefault(points) + 1;
            before = letter;
            space = false;
        }
        Close();
        if (line.Words.Count == 0) return null;
        line.Style = weight.MaxBy(w => w.Value).Key;
        line.Size = sizes.MaxBy(s => s.Value).Key;
        return line;
    }

    // ---- Blocks ----

    static bool Alike(PdfTextStyle a, PdfTextStyle b) => a.Face == b.Face && a.Bold == b.Bold && Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue) < 150;

    /// <summary>A line that is nearly all a link, in its own colour, is of the same text as the next one.</summary>
    static bool Kin(PdfTextLine a, PdfTextLine b) => Alike(a.Style, b.Style)
        || a.Style.Face == b.Style.Face && a.Style.Bold == b.Style.Bold && (a.Words.Any(w => Alike(w.Style, b.Style)) || b.Words.Any(w => Alike(w.Style, a.Style)));

    /// <summary>Where the lines begin, but for the quotation marks set outside the column.</summary>
    static double Start(IReadOnlyCollection<PdfTextLine> lines) => lines.Where(l => l.Text[0] is not ('"' or '\u201C' or '\u2018' or '\u00AB')).DefaultIfEmpty(lines.MinBy(l => l.Left)).Min(l => l.Left);

    internal static List<PdfTextBlock> Stack(List<PdfTextLine> lines, double farthest, double unlike = 1.12)
    {
        var blocks = new List<PdfTextBlock>();
        foreach (var line in lines.OrderByDescending(l => Math.Round(l.Baseline, 1)).ThenBy(l => l.Left))
        {
            PdfTextBlock best = null;
            var nearest = double.MaxValue;
            foreach (var block in blocks)
            {
                var last = block.Lines[^1];
                var down = last.Baseline - line.Baseline;
                if (last.Ends || down < line.Size * 0.6 || down > line.Size * farthest || down > nearest || Ratio(last.Size, line.Size) > unlike || !Kin(last, line)) continue;
                if (block.Lines.Count > 1 && down > (block.Lines[^2].Baseline - last.Baseline) * 1.5) continue;
                double left = block.Lines.Min(l => l.Left), right = block.Lines.Max(l => l.Right);
                var shared = Math.Min(right, line.Right) - Math.Max(left, line.Left);
                if (shared < Math.Min(right - left, line.Right - line.Left) * 0.5) continue;
                // A wide line over two columns belongs to neither
                if (Math.Abs(line.Left - left) > line.Size * 4 && Math.Abs(line.Right - right) > line.Size * 4 && Math.Abs(line.Left + line.Right - left - right) > line.Size * 2) continue;
                (best, nearest) = (block, down);
            }
            if (best == null) blocks.Add(best = new PdfTextBlock());
            best.Lines.Add(line);
        }
        return blocks;
    }

    static void TakeDropCaps(List<PdfTextBlock> blocks, List<PdfTextLine> caps)
    {
        foreach (var cap in caps)
        {
            var own = blocks.FirstOrDefault(b => b.Lines.Count == 1 && b.Lines[0] == cap);
            if (own == null) continue;
            var body = blocks.Where(b => b != own && b.Lines.Count > 1 && b.DropCap == null && b.Lines[0].Size * 1.8 < cap.Size && char.IsLetter(b.Lines[0].Text[0])
                && b.Lines[0].Baseline < cap.Baseline + cap.Size && b.Lines[0].Baseline > cap.Baseline + b.Lines[0].Size * 0.4
                && b.Lines[0].Left >= cap.Right - cap.Size * 0.3 && b.Lines[0].Left < cap.Right + cap.Size * 0.6).MinBy(b => b.Lines[0].Left);
            if (body == null) continue;
            body.DropCap = cap;
            blocks.Remove(own);
        }
    }

    static bool Beside(PdfTextBlock block, PdfTextLine line) => block.DropCap != null && line.Baseline > block.DropCap.Baseline - line.Size * 0.3;

    static void Measure(PdfTextBlock block)
    {
        var lines = block.Lines;
        block.Style = lines.GroupBy(l => l.Style).MaxBy(g => g.Sum(l => l.Letters)).Key;
        block.Size = lines.GroupBy(l => l.Size).MaxBy(g => g.Sum(l => l.Letters)).Key;
        var downs = lines.Zip(lines.Skip(1), (a, b) => a.Baseline - b.Baseline).OrderBy(d => d).ToList();
        block.Leading = downs.Count == 0 ? block.Size * 1.2 : downs[(downs.Count - 1) / 2];

        var plain = lines.Where(l => !Beside(block, l)).ToList();
        if (plain.Count == 0) plain = lines;
        block.Left = Start(lines);
        if (block.DropCap != null) block.Left = Math.Min(block.Left, block.DropCap.Left);
        block.Right = lines.Max(l => l.Right);
        if (lines.Count == 1) { block.Align = PdfAlign.Left; return; }

        var near = block.Size * 0.35;
        double Share(Func<PdfTextLine, double> of, double at) => plain.Count(l => Math.Abs(of(l) - at) < near) / (double)plain.Count;
        static double Middle(IEnumerable<double> values) { var all = values.OrderBy(v => v).ToList(); return all[all.Count / 2]; }
        double left = Share(l => l.Left, Middle(plain.Select(l => l.Left))), right = Share(l => l.Right, block.Right), center = Share(l => (l.Left + l.Right) / 2, Middle(plain.Select(l => (l.Left + l.Right) / 2)));
        // With two lines each keeps half of any edge: what both share says it
        if (left < 0.9 && center >= 0.9) { block.Align = PdfAlign.Center; return; }
        if (left < (lines.Count > 8 ? 0.5 : 0.9) && right >= 0.9 && lines.Max(l => l.Left) - lines.Min(l => l.Left) > block.Size * 3) { block.Align = PdfAlign.Right; return; }
        block.Align = left >= 0.5 ? right >= 0.5 && lines.Count > 2 && lines.Average(l => l.Letters) > 18 ? PdfAlign.Justified : PdfAlign.Left
            : center >= 0.6 ? PdfAlign.Center : right >= 0.6 ? PdfAlign.Right : PdfAlign.Left;
    }

    static void Paragraphs(PdfTextBlock block)
    {
        var lines = block.Lines;
        var flush = block.Align is PdfAlign.Left or PdfAlign.Justified;
        // The edge most lines keep: below it, a first line is indented (or hangs out)
        var edges = lines.Where(l => !Beside(block, l)).Select(l => l.Left).DefaultIfEmpty(block.Left).OrderBy(l => l).ToList();
        var edge = edges[(edges.Count - 1) / 3];
        var starts = new List<int> { 0 };
        for (var i = 1; i < lines.Count; i++)
        {
            PdfTextLine before = lines[i - 1], line = lines[i];
            var text = line.Text;
            var ended = EndOfSentence.IsMatch(before.Text);
            var shortLine = before.Right < block.Right - Math.Max(block.Size * 1.5, (block.Right - block.Left) * (block.Align == PdfAlign.Justified ? 0.06 : 0.25));
            var indented = flush && !Beside(block, line) && line.Left > edge + block.Size * 0.6 && before.Left < line.Left - block.Size * 0.5;
            // «BINGER (Cne)», and under it the title of the book: a title of its own, and not one in two lines
            var heading = flush && !Beside(block, line) && char.IsUpper(text[0]) && !Capitals(text) && Capitals(before.Text) && before.Right - block.Left < (block.Right - block.Left) * 0.5 && line.Right - line.Left > (before.Right - before.Left) * 1.3;
            var apart = before.Baseline - line.Baseline > block.Leading * 1.25;
            if (line.Bullet || heading || Item.IsMatch(text) && (ended || shortLine) || apart || indented && (ended || shortLine || char.IsUpper(text[0]) || !char.IsLetter(text[0])) || flush && ended && shortLine && !char.IsLower(text[0])) starts.Add(i);
        }
        for (var p = 0; p < starts.Count; p++)
        {
            int from = starts[p], to = p + 1 < starts.Count ? starts[p + 1] : lines.Count;
            var paragraph = Join(block, from, to);
            paragraph.Indent = flush && !(from == 0 && block.DropCap != null) ? Math.Max(0, lines[from].Left - (to - from > 1 ? Start(lines.GetRange(from + 1, to - from - 1)) : Math.Min(edge, lines[from].Left))) : 0;
            if (from > 0) paragraph.Gap = Math.Max(0, lines[from - 1].Baseline - lines[from].Baseline - block.Leading);
            (paragraph.Baseline, paragraph.Left, paragraph.Block) = (lines[from].Baseline, lines[from].Left, block);
            block.Paragraphs.Add(paragraph);
        }
    }

    /// <summary>But for what is in brackets.</summary>
    static bool Capitals(string text) => Regex.Replace(text, @"\([^)]*\)?", "") is var rest && rest.Count(char.IsUpper) > 1 && !rest.Any(char.IsLower);

    static bool HyphenInside(StringBuilder text)
    {
        for (var i = text.Length - 2; i >= 0 && !char.IsWhiteSpace(text[i]); i--) if (text[i] is '-' or '\u2010' or '\u2011') return true;
        return false;
    }

    static PdfParagraph Join(PdfTextBlock block, int from, int to)
    {
        var paragraph = new PdfParagraph();
        var text = new StringBuilder();
        PdfTextStyle? style = null;
        // A single stray letter in another style is not worth a mark that the model can lose
        var lines = block.Lines.Skip(from).Take(to - from).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            for (var w = 0; w < lines[i].Words.Count; w++)
            {
                var (word, own, _, _) = lines[i].Words[w];
                var glued = false;
                if (i > 0 && w == 0 && text.Length > 1 && text[^1] is '-' or '\u2010' or '\u2011' && text.Length > 1 && char.IsLetter(text[^2]))
                {
                    glued = true;
                    // «Onze-sans-» «femme»: the hyphen is of the word
                    if (char.IsLower(word[0]) && !HyphenInside(text)) text.Length--;
                }
                if (style is { } current && current != own && word.Any(char.IsLetterOrDigit))
                {
                    if (!glued) text.Append(' ');
                    text.Append('⟦').Append(paragraph.Styles.Count - 1).Append('⟧');
                    paragraph.Styles.Add(own);
                    style = own;
                }
                else
                {
                    if (style == null) { paragraph.Styles.Add(own); style = own; }
                    else if (!glued) text.Append(' ');
                }
                if (from == 0 && i == 0 && w == 0 && block.DropCap != null) text.Append(block.DropCap.Text.Trim());
                text.Append(word);
            }
        }
        paragraph.Text = text.ToString();
        return paragraph;
    }

    // ---- From one column to the next ----

    static void Chain(List<PdfTextBlock> blocks)
    {
        for (var i = 0; i + 1 < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.Lines.Count < 3 || block.Cell) continue;
            var end = block.Paragraphs[^1].Plain;
            if (EndOfSentence.IsMatch(end)) continue;
            // The next one in the content; or, if a title or a caption is between, the first in the column beside
            var next = blocks.Skip(i + 1).Take(4).FirstOrDefault(b => b.Previous == null && !b.Cell && b.DropCap == null && Math.Abs(b.Size - block.Size) < 0.3 && b.Angle == block.Angle && Alike(b.Style, block.Style)
                && char.IsLower(b.Paragraphs[0].Plain[0]) && b.Left > block.Right - block.Size && b.Top > block.Bottom);
            if (next == null) continue;
            block.Next = next;
            next.Previous = block;
        }
    }
}
