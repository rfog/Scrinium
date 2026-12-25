namespace Scrinium.Search.Scan;

/// <summary>Where the two pages of a book scanned open meet.</summary>
internal static class PageGutter
{
    /// <summary>It is looked for between these two places, in fractions of the width.</summary>
    public const double From = 0.35, To = 0.65;

    /// <summary>Wider than any single page is.</summary>
    public static bool LooksDouble(double width, double height) => width > height * 1.1;

    /// <summary>
    /// The strip near the middle that no word crosses; in it, the line where the shade of the spine is darkest, or the middle when there is none.
    /// </summary>
    /// <param name="page">Upright.</param>
    /// <param name="words">Words or lines, in dots of a picture of the page <paramref name="wordsWidth"/> wide.</param>
    /// <returns>As a fraction of the width.</returns>
    public static double Find(ScanImage page, IReadOnlyList<ScanWord> words, double wordsWidth)
    {
        int width = page.Width, first = (int)(width * From), last = Math.Max(first + 1, (int)(width * To));
        var crossed = new int[width + 1];
        if (wordsWidth > 0)
            foreach (var word in words)
            {
                crossed[Math.Clamp((int)(word.X * width / wordsWidth), 0, width)]++;
                crossed[Math.Clamp((int)Math.Ceiling((word.X + word.Width) * width / wordsWidth), 0, width)]--;
            }
        for (var x = 1; x <= width; x++) crossed[x] += crossed[x - 1];
        // A headline or a stain read as a word may go through the spine
        var few = crossed.AsSpan(first, last - first).ToArray().Min() + words.Count / 100;

        int from = first, to = last;
        double best = -1;
        for (var x = first; x < last; x++)
        {
            if (crossed[x] > few) continue;
            var end = x;
            while (end < last && crossed[end] <= few) end++;
            var centre = (x + end) / 2.0 / width;
            var worth = (end - x) * (1 - 2 * Math.Abs(centre - 0.5));
            if (worth > best) (best, from, to) = (worth, x, end);
            x = end;
        }

        if (Spine(page, from, to) is { } dark) return (dark + 0.5) / width;
        var middle = from > first && to < last ? (from + to) / 2.0 : Math.Clamp(width / 2.0, from, to); // with text on one side only, that side says nothing of the other
        return middle / width;
    }

    /// <summary>The darkest column among those clearly darker than what they have at both sides; null when there is none.</summary>
    static int? Spine(ScanImage page, int from, int to)
    {
        const double Least = 5;
        int width = page.Width, near = Math.Max(1, width / 400), far = Math.Max(4, width / 30);
        var sums = new double[width + 1];
        for (var x = 0; x < width; x++)
        {
            long sum = 0;
            // Not the edges: what is under the book is seen there
            for (int y = page.Height / 20, end = page.Height - y; y < end; y++) { var i = (y * width + x) * 3; sum += page.Rgb[i] * 3 + page.Rgb[i + 1] * 6 + page.Rgb[i + 2]; }
            sums[x + 1] = sums[x] + sum / 10.0 / Math.Max(1, page.Height - 2 * (page.Height / 20));
        }
        double Light(int a, int b) { a = Math.Clamp(a, 0, width - 1); b = Math.Clamp(b, a + 1, width); return (sums[b] - sums[a]) / (b - a); }
        int? found = null;
        var most = Least;
        for (var x = from; x < to; x++)
        {
            var here = Light(x - near, x + near + 1);
            var dip = Math.Min(Light(x - far - near, x - far + near), Light(x + far - near, x + far + near)) - here;
            if (dip > most) (most, found) = (dip, x);
        }
        return found;
    }
}
