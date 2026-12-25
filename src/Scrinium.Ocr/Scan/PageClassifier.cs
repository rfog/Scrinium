namespace Scrinium.Search.Scan;

/// <summary>What a person would say a page is. <see cref="PageKind"/> is another thing: how the page is best compressed.</summary>
public enum PageType { Blank, Text, Mixed, Picture }

/// <summary>
/// Tells the pages of a scan apart by what is left on them once the words that were read are taken away. The paper is measured around each spot, so its yellow, the shadow
/// of the spine and what shows through from the other side are not taken for a picture.
/// </summary>
internal static class PageClassifier
{
    /// <summary>Longest side, in pixels, of the drawing it looks at: more adds nothing but time.</summary>
    public const int Side = 900;

    /// <param name="page">Upright; about <see cref="Side"/> on its longest side.</param>
    /// <param name="words">In pixels of a drawing <paramref name="wordsWidth"/> wide.</param>
    public static PageType Classify(ScanImage page, IReadOnlyList<ScanWord> words, int wordsWidth) => Classify(page, words, wordsWidth, out _);

    internal static PageType Classify(ScanImage page, IReadOnlyList<ScanWord> words, int wordsWidth, out (double Picture, double Written, int Words) seen)
    {
        var (picture, loose, share, count, inside, _) = Look(page, words, wordsWidth);
        seen = (picture, share, count);

        if (count == 0) return picture < 0.006 && loose < inside * 0.004 ? PageType.Blank : PageType.Picture;
        if (picture < 0.012) return count >= 2 || words.Sum(x => x.Text.Count(char.IsLetter)) >= 4 ? PageType.Text : PageType.Blank;
        if (count < 15) return picture < 0.05 && count >= 3 ? PageType.Text : PageType.Picture;
        // A photograph that fills the page, with its caption on it
        if (picture > 0.5 && count < 80) return PageType.Picture;
        return picture < 0.03 ? PageType.Text : PageType.Mixed;
    }

    /// <summary>Where the pictures of the page are, from 0 to 1 of it.</summary>
    /// <param name="page">As in <see cref="Classify(ScanImage, IReadOnlyList{ScanWord}, int)"/>.</param>
    public static List<PageBox> Pictures(ScanImage page, IReadOnlyList<ScanWord> words, int wordsWidth)
    {
        var groups = Look(page, words, wordsWidth).Groups;
        // A drawing of loose strokes is several groups, and so is a photograph with a very light part
        for (var again = true; again;)
        {
            again = false;
            for (var i = 0; i < groups.Count && !again; i++)
                for (var j = i + 1; j < groups.Count && !again; j++)
                {
                    PageBox a = groups[i], b = groups[j];
                    double nearX = 25.0 / page.Width, nearY = 25.0 / page.Height;
                    if (a.Left - nearX > b.Right || b.Left - nearX > a.Right || a.Top - nearY > b.Bottom || b.Top - nearY > a.Bottom) continue;
                    groups[i] = new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));
                    groups.RemoveAt(j);
                    again = true;
                }
        }
        // What is left of a line under the text or of a stain
        return groups.Where(b => (b.Right - b.Left) * (b.Bottom - b.Top) > 0.008 && Math.Min((b.Right - b.Left) * page.Width, (b.Bottom - b.Top) * page.Height) >= 45).ToList();
    }

    static (double Picture, int Loose, double Written, int Words, double Inside, List<PageBox> Groups) Look(ScanImage page, IReadOnlyList<ScanWord> words, int wordsWidth)
    {
        const int Cell = 10;
        int w = page.Width, h = page.Height, cw = (w + Cell - 1) / Cell, ch = (h + Cell - 1) / Cell;
        var mean = new double[cw * ch]; var light = new double[cw * ch]; var spread = new double[cw * ch]; var colour = new double[cw * ch];
        var levels = new int[256];
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                Array.Clear(levels);
                double sum = 0, squares = 0, tinge = 0; var n = 0;
                for (var y = cy * Cell; y < Math.Min(h, (cy + 1) * Cell); y++)
                    for (var x = cx * Cell; x < Math.Min(w, (cx + 1) * Cell); x++)
                    {
                        var i = (y * w + x) * 3;
                        int r = page.Rgb[i], g = page.Rgb[i + 1], b = page.Rgb[i + 2], v = (299 * r + 587 * g + 114 * b) / 1000;
                        levels[v]++; sum += v; squares += v * v; n++;
                        tinge += Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                    }
                var c = cy * cw + cx;
                mean[c] = sum / n; spread[c] = Math.Sqrt(Math.Max(0, squares / n - mean[c] * mean[c])); colour[c] = tinge / n;
                var top = 0; var level = 255;
                while (level > 0 && (top += levels[level]) < n * 0.2) level--;
                light[c] = level;
            }

        // The paper around each cell: the lightest that is common there. A dark cover has none, and all of it is picture
        var paper = new double[cw * ch];
        var reach = Math.Max(3, Math.Max(cw, ch) / 8);
        var around = new List<double>();
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                around.Clear();
                for (var y = Math.Max(0, cy - reach); y <= Math.Min(ch - 1, cy + reach); y += 2)
                    for (var x = Math.Max(0, cx - reach); x <= Math.Min(cw - 1, cx + reach); x += 2) around.Add(light[y * cw + x]);
                around.Sort();
                paper[cy * cw + cx] = around[(int)(around.Count * 0.8)];
            }
        var tinges = colour.ToArray(); Array.Sort(tinges);
        var usualTinge = Math.Min(70, tinges[tinges.Length / 2]);

        var written = new bool[cw * ch];
        var scale = wordsWidth > 0 ? (double)w / wordsWidth : 1;
        var count = 0;
        foreach (var word in words ?? Array.Empty<ScanWord>())
        {
            count += CountOf(word.Text);
            var margin = Math.Max(3, word.Height * scale * 0.4);
            int x0 = (int)((word.X * scale - margin) / Cell), x1 = (int)(((word.X + word.Width) * scale + margin) / Cell), y0 = (int)((word.Y * scale - margin) / Cell), y1 = (int)(((word.Y + word.Height) * scale + margin) / Cell);
            for (var y = Math.Max(0, y0); y <= Math.Min(ch - 1, y1); y++)
                for (var x = Math.Max(0, x0); x <= Math.Min(cw - 1, x1); x++) written[y * cw + x] = true;
        }

        int edgeX = Math.Max(1, cw / 25), edgeY = Math.Max(1, ch / 25);
        var busy = new bool[cw * ch]; var drawn = new bool[cw * ch];
        for (var cy = edgeY; cy < ch - edgeY; cy++)
            for (var cx = edgeX; cx < cw - edgeX; cx++)
            {
                var c = cy * cw + cx;
                if (written[c]) continue;
                drawn[c] = paper[c] < 110 || spread[c] > 14;
                busy[c] = drawn[c] || mean[c] < paper[c] * 0.86 || colour[c] > usualTinge + 28;
            }

        // Only what holds together is a picture: not a page number the OCR missed or a line. And it has edges somewhere: paper gone yellow or badly lit has none
        var seenCells = new bool[cw * ch]; var group = new List<int>(); var groups = new List<PageBox>(); int inPicture = 0, loose = 0;
        for (var start = 0; start < busy.Length; start++)
        {
            if (!busy[start] || seenCells[start]) continue;
            group.Clear(); group.Add(start); seenCells[start] = true;
            int left = cw, right = 0, upper = ch, lower = 0, edges = 0;
            for (var k = 0; k < group.Count; k++)
            {
                int c = group[k], y = c / cw, x = c - y * cw;
                if (drawn[c]) edges++;
                left = Math.Min(left, x); right = Math.Max(right, x); upper = Math.Min(upper, y); lower = Math.Max(lower, y);
                for (var yy = Math.Max(0, y - 1); yy <= Math.Min(ch - 1, y + 1); yy++)
                    for (var xx = Math.Max(0, x - 1); xx <= Math.Min(cw - 1, x + 1); xx++)
                        if (busy[yy * cw + xx] && !seenCells[yy * cw + xx]) { seenCells[yy * cw + xx] = true; group.Add(yy * cw + xx); }
            }
            if (edges * 20 < group.Count) continue;
            var thin = Math.Min(right - left, lower - upper) < 3;
            if (thin || group.Count < 25) { loose += group.Count; continue; }
            inPicture += group.Count;
            groups.Add(new((double)left * Cell / w, (double)upper * Cell / h, Math.Min(1, (right + 1.0) * Cell / w), Math.Min(1, (lower + 1.0) * Cell / h)));
        }
        double inside = (cw - 2 * edgeX) * (ch - 2 * edgeY);
        return (inPicture / inside, loose, written.Count(v => v) / inside, count, inside, groups);
    }

    /// <summary>On the Mac each one is a whole line.</summary>
    static int CountOf(string text) => string.IsNullOrWhiteSpace(text) ? 0 : text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(t => t.Count(char.IsLetterOrDigit) >= 2);
}
