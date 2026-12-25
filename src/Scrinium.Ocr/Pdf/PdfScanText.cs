using System.Text;
using System.Text.RegularExpressions;
using LaminaPdf;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Scrinium.Search.Extraction;

/// <summary>
/// The text of scanned pages, that is in their picture, as blocks that can be rewritten. The hidden text of the OCR says which words there are and more or less where;
/// the picture says the rest: where each line stands, how big, dark and thick its letters are, and what paper is behind them. The kind of letter is told by how long
/// its words are. Pages are looked at one by one (<see cref="Add"/>) and understood together (<see cref="Finish"/>), since bold is only bold beside the rest.
/// </summary>
internal sealed class PdfScanText
{
    /// <summary>Pixels of the long side of a page: about 200 per inch in a sheet of A4.</summary>
    public const int LongSide = 2300;

    /// <summary>The paper of a page with the ink of its text painted out. Only what is under the text is true: the rest is a blur that takes no room.</summary>
    internal sealed record Paper(byte[] Jpeg2000, int Width, int Height, bool Gray);

    internal sealed class Page
    {
        public int Index;
        public double Height;                // points
        public Paper Clean;
        public readonly List<ScanLine> Lines = new();
        public List<PdfTextBlock> Blocks;
    }

    internal sealed class ScanLine
    {
        public PdfTextLine Text;
        public double Tall;                  // of an «x», in points
        public bool Capitals;                // what was measured is a capital
        public double Off;                   // the baseline of the OCR over the real one, in points
        public double Stroke;                // thickness against that height
        public double Slant;
        public double Wide;                  // of its words, against those of a font of one point; 0 when there are too few
        public double Level;                 // thickness of the level strokes against the upright ones
        public (int R, int G, int B) Ink;
        public readonly double[] Misfit = new double[3]; // against the words of each PdfFace
    }

    sealed class HiddenWord { public string Text; public double Left, Right, Baseline, Size; public int Order; public double? Until; public readonly HashSet<int> Pieces = new(); }

    readonly PdfRewriter.Ruler _ruler;
    readonly List<Page> _pages = new();

    public PdfScanText(PdfRewriter.Ruler ruler) => _ruler = ruler;

    /// <summary>Looks at a page. False when nothing in its picture matches the hidden text.</summary>
    /// <param name="wide">Width of the page as it is shown, in points.</param>
    public bool Add(int index, UglyToad.PdfPig.Content.Page letters, RenderedImage picture, double wide)
    {
        var view = new View(picture, wide);
        var page = new Page { Index = index, Height = view.Points(picture.Height) };
        var erased = new bool[picture.Width * picture.Height];
        var known = new bool[picture.Width * picture.Height];
        var hidden = WithoutDots(Spread(LinesOf(HiddenWords(letters)).ToList()));
        foreach (var words in hidden) if (Look(words, view, page.Height, erased, known) is { } line) page.Lines.Add(line);
        if (page.Lines.Count == 0) return false;
        for (var again = 0; again < 3 && Drift(page.Lines) is { } drift; again++)
        {
            // Some OCR leave their text farther and farther from the picture: back to its place, and looked at again
            foreach (var word in hidden.SelectMany(w => w)) word.Baseline -= drift(word.Baseline);
            page.Lines.Clear();
            Array.Clear(erased);
            Array.Clear(known);
            foreach (var words in hidden) if (Look(words, view, page.Height, erased, known) is { } line) page.Lines.Add(line);
        }
        // Still in disagreement: better the page as it was than its text over other lines
        if (page.Lines.Count == 0 || page.Lines.Count > 8 && page.Lines.Count(l => Adrift(l, 0.6)) > page.Lines.Count * 0.3) return false;
        page.Clean = view.Clean(erased, known);
        _pages.Add(page);
        return true;
    }

    static bool Adrift(ScanLine line, double most) => Math.Abs(line.Off) > line.Tall * most;

    /// <summary>How far the text of the OCR is from the letters it stands for at each height, if that is enough to take one line for the next; otherwise null.</summary>
    static Func<double, double> Drift(List<ScanLine> lines)
    {
        var known = lines.Where(l => !l.Capitals && l.Text.Letters > 12 && !Adrift(l, 0.65)).Select(l => (At: l.Text.Baseline + l.Off, l.Off, l.Tall)).OrderBy(l => l.At).ToList();
        if (known.Count < 8 || lines.Count(l => Adrift(l, 0.4)) < lines.Count * 0.1) return null;
        var tall = Median(known.Select(k => k.Tall));
        double best = 0, slope = 0, start = 0;
        foreach (var a in known)
            foreach (var b in known)
            {
                if (b.At - a.At < tall * 12) continue;
                var grows = (b.Off - a.Off) / (b.At - a.At);
                if (Math.Abs(grows) > 0.02) continue;
                var fit = known.Count(k => Math.Abs(a.Off + grows * (k.At - a.At) - k.Off) < tall * 0.18) - Math.Abs(grows); // the least that explains them
                if (fit > best) (best, slope, start) = (fit, grows, a.Off - grows * a.At);
            }
        if (best < known.Count * 0.3) return null;
        return at => start + slope * at;
    }

    // ---- The hidden text ----

    static List<HiddenWord> HiddenWords(UglyToad.PdfPig.Content.Page page)
    {
        var words = new List<HiddenWord>();
        HiddenWord word = null;
        var text = new StringBuilder();
        var order = 0;
        void Close() { if (word != null && text.Length > 0) { word.Text = text.ToString(); words.Add(word); } word = null; text.Clear(); }
        foreach (var letter in page.Letters)
        {
            order++;
            PdfPoint from = letter.StartBaseLine, to = letter.EndBaseLine;
            // Only level text: what goes up the edge stays as it is
            if (string.IsNullOrWhiteSpace(letter.Value) || to.X <= from.X || Math.Abs(to.Y - from.Y) > (to.X - from.X) * 0.06) { Close(); continue; }
            if (word != null && (from.X > word.Right + letter.PointSize * 0.25 || from.X < word.Right - letter.PointSize * 0.5 || Math.Abs(from.Y - word.Baseline) > letter.PointSize * 0.3)) Close();
            word ??= new HiddenWord { Left = from.X, Baseline = from.Y, Size = letter.PointSize, Order = order };
            word.Pieces.Add(letter.TextSequence);
            text.Append(letter.Value);
            word.Right = Math.Max(word.Right, to.X);
        }
        Close();
        return words;
    }

    /// <summary>Words one after another at the same height. The OCR gives each a height of its own, by whether it has an «l» or a «p».</summary>
    static IEnumerable<List<HiddenWord>> LinesOf(List<HiddenWord> words)
    {
        var line = new List<HiddenWord>();
        foreach (var word in words)
        {
            if (line.Count > 0)
            {
                var last = line[^1];
                var size = Math.Max(Median(line.Select(w => w.Size)), Math.Min(word.Size, last.Size));
                double middle = word.Baseline + word.Size * 0.3, before = last.Baseline + last.Size * 0.3;
                if (Math.Abs(middle - before) > size * 0.45 || word.Left < last.Right - size * 0.5 || word.Left > last.Right + size * 1.6) { yield return line; line = new(); }
            }
            line.Add(word);
        }
        if (line.Count > 0) yield return line;
    }

    /// <summary>A justified line of few words in a narrow column has gaps as wide as those between columns, but all alike and as long as the line above or below.</summary>
    static List<List<HiddenWord>> Spread(List<List<HiddenWord>> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var joined = new List<HiddenWord>(lines[i]);
            var to = i;
            while (to + 1 < lines.Count && lines[to + 1][0] is var next && next.Left > joined[^1].Right && next.Left < joined[^1].Right + next.Size * 5
                && Math.Abs(next.Baseline - joined[^1].Baseline) < Math.Max(next.Size, joined[^1].Size) * 0.5) joined.AddRange(lines[++to]);
            if (to == i || joined.Count < 3 || joined.Any(w => w.Text.Any(char.IsDigit))) continue;
            var gaps = joined.Zip(joined.Skip(1), (a, b) => b.Left - a.Right).ToList();
            if (gaps.Max() > gaps.Min() * 1.4) continue;
            bool AsLong(int k) => k >= 0 && k < lines.Count && Math.Abs(lines[k][0].Left - joined[0].Left) < joined[0].Size * 0.6 && Math.Abs(lines[k][^1].Right - joined[^1].Right) < joined[0].Size * 0.6;
            if (!AsLong(i - 1) && !AsLong(to + 1)) continue;
            lines.RemoveRange(i, to - i + 1);
            lines.Insert(i, joined);
        }
        return lines;
    }

    static readonly Regex Dots = new(@"^[.·…_–—-]+$", RegexOptions.Compiled);

    /// <summary>
    /// The OCR reads some of the dots of an index, as words beside the title or the page. They stay in the picture. Its box of a page number can be too high to measure
    /// the number, so each title is told here that it ends before one: otherwise the whole index would be taken for a paragraph.
    /// </summary>
    static List<List<HiddenWord>> WithoutDots(List<List<HiddenWord>> lines)
    {
        var dotted = 0;
        var numbers = new List<HiddenWord>();
        foreach (var line in lines)
            if (line.Count == 1 && line[0].Text.All(char.IsDigit)) numbers.Add(line[0]);
            else if (line.Count == 2 && Dots.IsMatch(line[0].Text) && line[1].Text.All(char.IsDigit)) { dotted++; line.RemoveAt(0); numbers.Add(line[0]); }
        var edge = Median(numbers.Select(n => n.Right));
        numbers.RemoveAll(n => Math.Abs(n.Right - edge) > n.Size);
        if (dotted == 0 || numbers.Count < 3) return lines;
        foreach (var page in numbers)
        {
            var title = lines.Where(l => l[^1].Right < page.Left && l[^1] is var last && Math.Abs(last.Baseline - page.Baseline) < Math.Min(last.Size, page.Size) * 0.6).MaxBy(l => l[^1].Right);
            if (title == null) continue;
            while (title.Count > 1 && Dots.IsMatch(title[^1].Text)) title.RemoveAt(title.Count - 1);
            title[^1].Until = page.Left;
        }
        return lines;
    }

    static double Median(IEnumerable<double> values) { var all = values.OrderBy(v => v).ToList(); return all.Count == 0 ? 0 : all[all.Count / 2]; }

    /// <summary>The average of the middle half: finer than the median for what is only a few pixels.</summary>
    static double Usual(List<double> values)
    {
        values.Sort();
        return values.Count == 0 ? 0 : values.Skip(values.Count / 4).Take(Math.Max(1, values.Count / 2)).Average();
    }

    // ---- The picture ----

    ScanLine Look(List<HiddenWord> words, View view, double pageHeight, bool[] erased, bool[] known)
    {
        var size = Median(words.Select(w => w.Size));
        double left = words.Min(w => w.Left), right = words.Max(w => w.Right);
        var text = string.Join(" ", words.Select(w => w.Text));
        if (!text.Any(char.IsLetterOrDigit)) return null;
        // With room above and below, but without reaching the next lines
        double top = pageHeight - words.Max(w => w.Baseline + w.Size * 0.95), bottom = pageHeight - words.Min(w => w.Baseline - w.Size * 0.3);
        int x1 = view.Column(left - size * 0.1), x2 = view.Column(right + size * 0.1), y1 = view.Row(top), y2 = view.Row(bottom);
        if (x2 - x1 < 4 || y2 - y1 < 6) return null;
        if (view.InkOf(x1, y1, x2, y2, view.Pixels(size * 0.4)) is not { } ink) return null;

        // How much ink each row has, without underlining
        int rows = y2 - y1 + 1, columns = x2 - x1 + 1;
        var profile = new double[rows];
        for (var y = 0; y < rows; y++)
        {
            // Run by run: an underlining that is not quite level is in several rows, a piece in each
            for (int x = x1, run = 0; x <= x2 + 1; x++)
                if (x <= x2 && ink.Is(view, x, y + y1)) run++; else { if (run < rows * 0.9) profile[y] += run; run = 0; }
        }
        var total = profile.Sum();
        if (total < rows || total > rows * columns * 0.75) return null;
        // The band of the letters without tails is where most ink is; its edges are where it changes most
        int foot = 0, head = 0;
        double drop = 0, rise = 0;
        double At(int y) => y < 0 || y >= rows ? 0 : profile[y];
        double Step(int y) => (At(y) + At(y + 1) - At(y + 2) - At(y + 3)) / 2; // between y + 1 and y + 2
        for (var y = rows / 3; y < rows; y++) if (Step(y) > drop) (drop, foot) = (Step(y), y + 1);
        var capitals = !text.Any(char.IsLower) || text.Count(char.IsLower) < text.Count(c => char.IsUpper(c) || char.IsDigit(c));
        // The top of the letters with a stem can be as sharp as that of the others: which one it is, by how high the words are and the letters they have
        bool stems = text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhkltáéíóúàèìòùâêîôûäëïöü".Contains(c)), tails = text.Any(c => "gjpqyç,;".Contains(c));
        var expected = (words.Max(w => w.Baseline + w.Size * 0.918) - words.Min(w => w.Baseline - w.Size * 0.26)) * (capitals ? 0.7 : 0.47) / ((stems ? 0.7 : 0.47) + (tails ? 0.21 : 0));
        int least = view.Pixels(expected * 0.65), most = Math.Max(least + 2, view.Pixels(expected * 1.4));
        for (var y = foot - least - 1; y >= Math.Max(-2, foot - most - 1); y--) if (-Step(y) > rise) (rise, head) = (-Step(y), y + 2);
        var tall = view.Points(foot - head + 1);
        if (drop <= 0 || rise <= 0 || foot <= head) return null;

        var baseline = pageHeight - view.Points(y1 + foot + 1);
        var result = new ScanLine { Tall = tall, Capitals = capitals, Off = Median(words.Select(w => w.Baseline)) - baseline, Ink = ink.Colour };
        (result.Stroke, result.Slant, result.Level) = Shape(view, ink, x1, x2, y1 + head, y1 + foot);

        // What is taken off the paper: the letters and the blur around them, in the boxes of the words
        double over = result.Capitals ? 1.5 : 1.95, under = result.Capitals ? 0.45 : 0.65;
        int first = Math.Max(0, y1 + foot - (int)((foot - head + 1) * over)), end = Math.Min(view.Height - 1, y1 + foot + (int)((foot - head + 1) * under));
        // The OCR can say that a word ends before its last letter does: on until there is a gap
        int Ends(int from, int step, int upper, int lower)
        {
            int last = from, blank = 0, gap = Math.Max(2, view.Pixels(size * 0.12));
            for (var x = from; x >= 0 && x < view.Width && Math.Abs(x - from) <= view.Pixels(size * 1.2) && blank <= gap; x += step)
            {
                var any = false;
                for (var y = upper; y <= lower && !any; y++) any = ink.Is(view, x, y);
                if (any) (last, blank) = (x, 0); else blank++;
            }
            return last;
        }
        (left, right) = (Math.Min(left, view.Points(Ends(view.Column(left), -1, y1 + head, y1 + foot))), Math.Max(right, view.Points(Ends(view.Column(right), 1, y1 + head, y1 + foot) + 1)));
        // An underlining goes out with the letters, also between the words; a rule of the page goes on beyond them, and stays
        int under1 = 0, reach = view.Pixels(size * 1.2);
        bool Rule(int y) => Enumerable.Range(-2, 5).Any(d => y + d >= 0 && y + d < view.Height && (x1 - reach >= 0 && ink.Is(view, x1 - reach, y + d) || x2 + reach < view.Width && ink.Is(view, x2 + reach, y + d)));
        for (var y = y1 + foot + 1; y <= Math.Min(view.Height - 1, y1 + foot + (foot - head + 1)); y++)
        {
            int run = 0, longest = 0;
            for (var x = x1; x <= x2; x++) if (ink.Is(view, x, y)) longest = Math.Max(longest, ++run); else run = 0;
            if (longest <= (foot - head + 1) * 3) continue;
            if (Rule(y)) { end = Math.Min(end, y - 3); break; }
            if (under1 == 0) under1 = y - 2;
            end = Math.Max(end, Math.Min(view.Height - 1, y + 3));
        }
        if (under1 > 0) (left, right) = (Math.Min(left, view.Points(Ends(view.Column(left), -1, under1, end))), Math.Max(right, view.Points(Ends(view.Column(right), 1, under1, end) + 1)));
        if (under1 > 0) view.Erase(ink, view.Column(left - size * 0.2), under1, view.Column(right + size * 0.2), end, erased);
        foreach (var word in words)
            view.Erase(ink, view.Column((word == words[0] ? left : word.Left) - size * 0.2), first, view.Column((word == words[^1] ? right : word.Right) + size * 0.2), end, erased);
        view.Mark(known, view.Column(left - size * 0.4), first - 3, view.Column(right + size * 0.4), end + 3);

        var line = result.Text = new PdfTextLine { Left = left, Right = right, Baseline = baseline, Order = words[0].Order, Letters = words.Sum(w => w.Text.Length), Ends = words[^1].Until != null, Until = words[^1].Until };
        foreach (var word in words) { line.Words.Add((word.Text, default, word.Left, word.Right)); line.Pieces.UnionWith(word.Pieces); }
        line.Cover = (left - size * 0.4, pageHeight - view.Points(end + 3), right + size * 0.4, pageHeight - view.Points(first - 3));
        Compare(words, result);
        return result;
    }

    /// <summary>How thick the upright strokes are against the height, and how much they lean.</summary>
    static (double Stroke, double Slant, double Level) Shape(View view, Ink ink, int x1, int x2, int y1, int y2)
    {
        var runs = new List<double>();
        for (var y = y1 + (y2 - y1) / 4; y <= y2 - (y2 - y1) / 4; y++)
            for (var (x, run) = (x1, 0.0); x <= x2 + 1; x++)
                if (x <= x2 && ink.Share(view, x, y) is var share && share > 0.2) run += share; else { if (run > 0.5) runs.Add(run); run = 0; }
        double tall = y2 - y1 + 1, best = 0, slant = 0;
        // Upright strokes pile up in few columns once the lines are pushed back by their own lean
        for (var lean = -0.1; lean <= 0.36; lean += 0.05)
        {
            var piles = new double[x2 - x1 + 2 + (int)(tall * 0.5) * 2];
            for (var y = y1; y <= y2; y++)
                for (var x = x1; x <= x2; x++)
                    if (ink.Is(view, x, y)) piles[Math.Clamp((int)Math.Round(x - x1 - (y2 - y) * lean + tall * 0.5), 0, piles.Length - 1)]++;
            var score = piles.Sum(p => p * p);
            if (score > best * 1.001) (best, slant) = (score, lean);
        }
        // The level strokes: the runs downwards that are not a whole upright one
        var falls = new List<double>();
        for (var x = x1; x <= x2; x++)
            for (var (y, run) = (y1, 0.0); y <= y2 + 1; y++)
                if (y <= y2 && ink.Share(view, x, y) is var share && share > 0.2) run += share; else { if (run > 0.5 && run < tall * 0.5) falls.Add(run); run = 0; }
        var stroke = Usual(runs);
        return (stroke / tall, slant, stroke > 0 ? Usual(falls) / stroke : 1);
    }

    /// <summary>In the right font all the words are as long as expected, but for a common factor.</summary>
    void Compare(List<HiddenWord> words, ScanLine line)
    {
        var long_ = words.Where(w => w.Text.Length >= 4 && w.Text.All(c => c < 0x250)).ToList();
        var fair = words.Where(w => w.Text.Length >= 3).ToList();
        var plain = new PdfTextStyle(PdfFace.Serif, false, false, 0, 0, 0);
        if (fair.Sum(w => w.Text.Length) >= 8) line.Wide = fair.Sum(w => w.Right - w.Left) / fair.Sum(w => _ruler.Width(plain, w.Text));
        if (long_.Count < 3) return;
        for (var face = 0; face < 3; face++)
        {
            var style = new PdfTextStyle((PdfFace)face, false, false, 0, 0, 0);
            var factors = long_.ConvertAll(w => Math.Log((w.Right - w.Left) / _ruler.Width(style, w.Text)));
            var usual = Median(factors);
            line.Misfit[face] = factors.Sum(f => Math.Min(0.25, Math.Abs(f - usual)));
        }
    }

    // ---- All together ----

    public IReadOnlyList<Page> Finish()
    {
        var all = _pages.SelectMany(p => p.Lines).ToList();
        if (all.Count == 0) return _pages;
        var usual = Typed(all, false);
        foreach (var page in _pages)
        {
            var typed = Typed(page.Lines, usual);
            var farthest = typed ? 2.7 : 2.1; // a typewriter with double spacing
            foreach (var line in page.Lines) (line.Text.Size, line.Text.Style) = (line.Tall / (line.Capitals ? 0.7 : 0.47), default);
            var of = page.Lines.ToDictionary(l => l.Text);
            SameWidth(page.Lines, of);
            Even(page.Lines);
            // A line alone says little: the letter is told by the column it is in
            foreach (var column in PdfTextBlocks.Stack(page.Lines.ConvertAll(l => l.Text), farthest)) Dress(column.Lines.ConvertAll(l => of[l]), typed);
            Even(page.Lines);
            var blocks = PdfTextBlocks.FromLines(page.Lines.ConvertAll(l => l.Text), even: lines =>
            {
                var own = lines.ConvertAll(l => of[l]);
                var ink = ColourOf(own);
                var style = own.GroupBy(l => l.Text.Style).MaxBy(g => g.Sum(l => l.Text.Letters)).Key with { Italic = Weighted(own, l => l.Slant) >= 0.13, Red = ink.R, Green = ink.G, Blue = ink.B };
                foreach (var line in own)
                {
                    line.Text.Style = style;
                    for (var w = 0; w < line.Text.Words.Count; w++) line.Text.Words[w] = line.Text.Words[w] with { Style = style };
                }
            }, farthest: farthest);
            page.Blocks = blocks;
        }
        return _pages;
    }

    /// <summary>
    /// The height of an «x» is only a few pixels, and a line can be measured one short, or by its accents. Its width is known much better: lines of a column whose words
    /// are as wide as those of the rest are as high too.
    /// </summary>
    static void SameWidth(List<ScanLine> lines, Dictionary<PdfTextLine, ScanLine> of)
    {
        foreach (var column in PdfTextBlocks.Stack(lines.ConvertAll(l => l.Text), 2.7, 1.45))
        {
            var rest = column.Lines.ConvertAll(l => of[l]).Where(l => l.Wide > 0).ToList();
            while (rest.Count > 0)
            {
                var wide = Weighted(rest, l => l.Wide);
                var alike = rest.Where(l => Math.Abs(l.Wide / wide - 1) < 0.07).ToList();
                var size = Weighted(alike, l => l.Text.Size);
                foreach (var line in alike) { line.Tall *= size / line.Text.Size; line.Text.Size = size; }
                rest.RemoveAll(alike.Contains);
            }
        }
    }

    /// <summary>All the letters are as wide as each other: a typewriter. A few words do not say it.</summary>
    static bool Typed(List<ScanLine> lines, bool usual)
    {
        double sans = lines.Sum(l => l.Misfit[0]), serif = lines.Sum(l => l.Misfit[1]), mono = lines.Sum(l => l.Misfit[2]);
        return lines.Where(l => l.Misfit.Sum() > 0).Sum(l => l.Text.Letters) < 80 ? usual : mono < Math.Min(sans, serif) * (usual ? 1.1 : 0.75); // a list of names in a typed document says little by itself
    }

    static void Dress(List<ScanLine> lines, bool typed)
    {
        double Of(Func<ScanLine, double> of) => lines.Sum(l => of(l) * l.Text.Letters) / lines.Sum(l => l.Text.Letters);
        // Serifs, and the thin level strokes that go with them. In heavy letters they are thinner also without serifs
        static double Thin(ScanLine l) => l.Level - (0.8 - Math.Max(0, l.Stroke / (l.Capitals ? 0.75 : 1) - 0.25) * 2.2);
        var face = Typed(lines, typed) ? PdfFace.Mono : Of(Thin) < 0 ? PdfFace.Serif : PdfFace.Sans;
        var heavy = face switch { PdfFace.Mono => 0.18, PdfFace.Serif => 0.266, _ => 0.205 };
        var usual = Of(l => l.Stroke);
        bool Bold(ScanLine l) => (Math.Abs(l.Stroke - usual) < usual * 0.2 ? usual : l.Stroke) > heavy * (l.Capitals ? 0.75 : 1);
        // Height of an «x» and of a capital in the fonts that take their place
        var (x, capital) = face switch { PdfFace.Serif => (0.448, 0.662), PdfFace.Mono => (0.423, 0.571), _ => (0.519, 0.716) };
        foreach (var line in lines)
        {
            var (r, g, b) = ColourOf(new List<ScanLine> { line });
            line.Text.Style = new PdfTextStyle(face, Bold(line), false, r, g, b);
            line.Text.Size = line.Tall / (line.Capitals ? capital : x);
        }
    }

    static double Weighted(IEnumerable<ScanLine> lines, Func<ScanLine, double> of)
    {
        var all = lines.OrderBy(of).ToList();
        double half = all.Sum(l => l.Text.Letters) / 2.0, so = 0;
        foreach (var line in all) if ((so += line.Text.Letters) >= half) return of(line);
        return 0;
    }

    /// <summary>A pixel more or less is a tenth of a small letter: sizes that are nearly the same become the same.</summary>
    static void Even(List<ScanLine> lines)
    {
        var rest = lines.OrderByDescending(l => l.Text.Letters).ToList();
        while (rest.Count > 0)
        {
            var middle = rest[0].Text.Size;
            for (var again = 0; again < 3; again++) middle = Weighted(rest.Where(l => Near(l, middle)), l => l.Text.Size) is > 0 and var better ? better : middle;
            var group = rest.Where(l => Near(l, middle)).ToList();
            if (group.Count == 0) group.Add(rest[0]);
            foreach (var line in group) line.Text.Size = middle;
            rest.RemoveAll(group.Contains);
        }
        static bool Near(ScanLine line, double size) => Math.Max(line.Text.Size, size) / Math.Min(line.Text.Size, size) < 1.13;
    }

    /// <summary>In thousandths; what is nearly black is black, and what is nearly white, white.</summary>
    static (int R, int G, int B) ColourOf(List<ScanLine> lines)
    {
        double r = Weighted(lines, l => l.Ink.R), g = Weighted(lines, l => l.Ink.G), b = Weighted(lines, l => l.Ink.B);
        double low = Math.Min(r, Math.Min(g, b)), high = Math.Max(r, Math.Max(g, b));
        if (high - low < 28) { r = g = b = (r + g + b) / 3; if (r < 95) r = g = b = r < 60 ? 0 : r * 0.6; else if (r > 225) r = g = b = 255; }
        return ((int)Math.Round(r / 0.255), (int)Math.Round(g / 0.255), (int)Math.Round(b / 0.255));
    }

    // ---- Pixels ----

    /// <summary>The paper of a line and the colour written on it.</summary>
    internal sealed class Ink
    {
        public (int R, int G, int B) Colour;
        public int R, G, B;       // the paper
        public int Far;           // from the paper to the ink
        /// <summary>How much of a pixel is ink: a stroke of two pixels and a half is told from one of two.</summary>
        public double Share(View view, int x, int y) => Math.Min(1, view.Distance(x, y, R, G, B) / (double)Far);
        public bool Is(View view, int x, int y) => view.Distance(x, y, R, G, B) * 2 > Far;
    }

    internal sealed class View
    {
        readonly byte[] _pixels; // RGBA
        readonly double _scale;  // pixels per point
        public readonly int Width, Height;

        public View(RenderedImage picture, double wide)
        {
            (_pixels, Width, Height) = (picture.Rgba, picture.Width, picture.Height);
            _scale = Width / wide;
        }

        public double Points(double pixels) => pixels / _scale;
        public int Pixels(double points) => (int)Math.Round(points * _scale);
        public int Column(double points) => Math.Clamp((int)Math.Round(points * _scale), 0, Width - 1);
        public int Row(double points) => Math.Clamp((int)Math.Round(points * _scale), 0, Height - 1);

        public int Distance(int x, int y, int r, int g, int b)
        {
            var at = (y * Width + x) * 4;
            return Math.Max(Math.Abs(_pixels[at] - r), Math.Max(Math.Abs(_pixels[at + 1] - g), Math.Abs(_pixels[at + 2] - b)));
        }

        /// <summary>Null when there is nothing written there: the colour most of it has is the paper, and the one farthest from it, the ink.</summary>
        /// <param name="around">Heavy capitals can have more ink than paper: some of what is outside counts too.</param>
        public Ink InkOf(int x1, int y1, int x2, int y2, int around)
        {
            var counts = new Dictionary<int, (int N, int R, int G, int B)>();
            var all = (y2 - y1 + 1) * (x2 - x1 + 1);
            for (var y = Math.Max(0, y1 - around); y <= Math.Min(Height - 1, y2 + around); y++)
                for (var x = Math.Max(0, x1 - around); x <= Math.Min(Width - 1, x2 + around); x++)
                {
                    var at = (y * Width + x) * 4;
                    int r = _pixels[at], g = _pixels[at + 1], b = _pixels[at + 2], key = (r >> 4 << 8) | (g >> 4 << 4) | b >> 4;
                    var c = counts.GetValueOrDefault(key);
                    counts[key] = (c.N + 1, c.R + r, c.G + g, c.B + b);
                }
            var most = counts.MaxBy(c => c.Value.N).Value;
            var ink = new Ink { R = most.R / most.N, G = most.G / most.N, B = most.B / most.N };
            var far = new int[256];
            for (var y = y1; y <= y2; y++) for (var x = x1; x <= x2; x++) far[Distance(x, y, ink.R, ink.G, ink.B)]++;
            var left = Math.Max(3, all / 50);
            var edge = 255;
            while (edge > 0 && (left -= far[edge]) > 0) edge--;
            if (edge < 45) return null;
            ink.Far = edge;
            // The heart of the strokes, without the greys of their edges
            long red = 0, green = 0, blue = 0, n = 0;
            for (var y = y1; y <= y2; y++)
                for (var x = x1; x <= x2; x++)
                {
                    if (Distance(x, y, ink.R, ink.G, ink.B) < edge * 0.9) continue;
                    var at = (y * Width + x) * 4;
                    (red, green, blue, n) = (red + _pixels[at], green + _pixels[at + 1], blue + _pixels[at + 2], n + 1);
                }
            ink.Colour = ((int)(red / Math.Max(1, n)), (int)(green / Math.Max(1, n)), (int)(blue / Math.Max(1, n)));
            return ink;
        }

        const int Around = 4;

        public void Erase(Ink ink, int x1, int y1, int x2, int y2, bool[] erased)
        {
            for (var y = y1; y <= y2; y++)
                for (var x = x1; x <= x2; x++)
                {
                    if (Distance(x, y, ink.R, ink.G, ink.B) * 3 < ink.Far) continue; // also the grey around them
                    for (var v = Math.Max(0, y - Around); v <= Math.Min(Height - 1, y + Around); v++)
                        for (var u = Math.Max(0, x - Around); u <= Math.Min(Width - 1, x + Around); u++) erased[v * Width + u] = true;
                }
        }

        public void Mark(bool[] map, int x1, int y1, int x2, int y2)
        {
            for (var y = Math.Max(0, y1); y <= Math.Min(Height - 1, y2); y++) Array.Fill(map, true, y * Width + x1, x2 - x1 + 1);
        }

        /// <summary>The paper alone, at half the size: where there was ink, and far from any text, it goes on from what is around.</summary>
        public Paper Clean(bool[] erased, bool[] known)
        {
            int w = (Width + 1) / 2, h = (Height + 1) / 2;
            var level = new Level(w, h);
            for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                {
                    var i = y * Width + x;
                    if (erased[i] || !known[i]) continue;
                    level.Put(y / 2 * w + x / 2, _pixels[i * 4], _pixels[i * 4 + 1], _pixels[i * 4 + 2], 1);
                }
            level.Fill();
            var rgb = new byte[w * h * 3];
            var gray = true;
            for (var i = 0; i < w * h; i++)
            {
                for (var c = 0; c < 3; c++) rgb[i * 3 + c] = (byte)Math.Clamp((int)Math.Round(level.Colour[i * 3 + c]), 0, 255);
                if (gray && Math.Max(rgb[i * 3], Math.Max(rgb[i * 3 + 1], rgb[i * 3 + 2])) - Math.Min(rgb[i * 3], Math.Min(rgb[i * 3 + 1], rgb[i * 3 + 2])) > 6) gray = false;
            }
            return new Paper(Scan.Jpeg2000Encoder.Encode(rgb, w, h, gray, 70), w, h, gray);
        }
    }

    /// <summary>Holes are filled with what is around them, from smaller and smaller copies of the picture.</summary>
    sealed class Level
    {
        readonly int _w, _h;
        readonly float[] _weight;
        public readonly float[] Colour;

        public Level(int w, int h) { (_w, _h) = (w, h); _weight = new float[w * h]; Colour = new float[w * h * 3]; }

        public void Put(int i, float r, float g, float b, float weight)
        {
            Colour[i * 3] += r * weight; Colour[i * 3 + 1] += g * weight; Colour[i * 3 + 2] += b * weight;
            _weight[i] += weight;
        }

        /// <summary>From sums to colours, with a colour everywhere.</summary>
        public void Fill()
        {
            var holes = false;
            for (var i = 0; i < _weight.Length; i++)
            {
                if (_weight[i] <= 0) { holes = true; continue; }
                for (var c = 0; c < 3; c++) Colour[i * 3 + c] /= _weight[i];
            }
            if (!holes) return;
            if (_w == 1 && _h == 1) { for (var c = 0; c < 3; c++) Colour[c] = 255; return; }
            var small = new Level((_w + 1) / 2, (_h + 1) / 2);
            for (var y = 0; y < _h; y++)
                for (var x = 0; x < _w; x++)
                {
                    var i = y * _w + x;
                    if (_weight[i] > 0) small.Put(y / 2 * small._w + x / 2, Colour[i * 3], Colour[i * 3 + 1], Colour[i * 3 + 2], Math.Min(1, _weight[i]));
                }
            small.Fill();
            for (var y = 0; y < _h; y++)
                for (var x = 0; x < _w; x++)
                {
                    var i = y * _w + x;
                    if (_weight[i] > 0) continue;
                    // Between the four nearest, so that no squares are seen
                    float u = Math.Clamp((x - 0.5f) / 2, 0, small._w - 1), v = Math.Clamp((y - 0.5f) / 2, 0, small._h - 1);
                    int a = (int)u, b = (int)v, a2 = Math.Min(a + 1, small._w - 1), b2 = Math.Min(b + 1, small._h - 1);
                    float p = u - a, q = v - b;
                    for (var c = 0; c < 3; c++)
                        Colour[i * 3 + c] = (small.Colour[(b * small._w + a) * 3 + c] * (1 - p) + small.Colour[(b * small._w + a2) * 3 + c] * p) * (1 - q)
                            + (small.Colour[(b2 * small._w + a) * 3 + c] * (1 - p) + small.Colour[(b2 * small._w + a2) * 3 + c] * p) * q;
                }
        }
    }
}
