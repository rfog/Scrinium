using System;
using System.Collections.Generic;
using System.Linq;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Util;

namespace Scrinium.Search.Extraction;

/// <summary>
/// The words of a page, in reading order and without the text drawn several times in the same place. Some programs do that to make it look bold, and PdfPig gives every
/// copy («llaa»), so the words could not be found.
/// </summary>
static class PdfLetters
{
    public static IEnumerable<Word> WordsOf(Page page)
    {
        var letters = Unique(page.Letters);
        return InReadingOrder(DefaultWordExtractor.Instance.GetWords(letters).ToList(), letters);
    }

    /// <summary>
    /// PdfPig gives the words by the exact height of their letters. With several columns, or with the text of an OCR, where every word sits at its own
    /// height, that mixes them and no phrase is found. The order they were written in, or the one of the lines seen, is taken where it clearly reads better:
    /// some programs write a page in any order, so none of the three is always right.
    /// </summary>
    static List<Word> InReadingOrder(List<Word> words, IReadOnlyList<Letter> letters)
    {
        if (words.Count < 3) return words;
        var boxes = new Dictionary<Word, Box>(words.Count, ReferenceEqualityComparer.Instance);
        foreach (var word in words) boxes[word] = new Box(word);
        var written = new Dictionary<Letter, int>(letters.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < letters.Count; i++) written[letters[i]] = i;

        var best = words;
        var clear = Math.Max(1, words.Count * 0.02);
        var score = FollowedByTheNext(words, boxes) + clear;
        foreach (var order in new[] { words.OrderBy(w => w.Letters.Min(l => written.TryGetValue(l, out var at) ? at : int.MaxValue)).ToList(), ByLines(words, boxes) })
        {
            var other = FollowedByTheNext(order, boxes);
            if (other <= score) continue;
            (best, score) = (order, other + clear);
        }
        return best;
    }

    /// <summary>How many words are followed by the one that goes after them: the one beside, or the one that starts the next line under the same margin.</summary>
    static int FollowedByTheNext(List<Word> words, Dictionary<Word, Box> boxes)
    {
        var count = 0;
        var start = boxes[words[0]]; // of the line
        for (var i = 1; i < words.Count; i++)
        {
            Box a = boxes[words[i - 1]], b = boxes[words[i]];
            double height = Math.Max(a.Height, b.Height), gap = b.Left - a.Right;
            if (Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom) >= Math.Min(a.Height, b.Height) * 0.5 && gap > -height * 0.5 && gap < height * 1.5) { count++; continue; }
            var down = a.Middle - b.Middle;
            if (down > height * 0.5 && down < height * 4 && Math.Abs(b.Left - start.Left) < height * 4) count++;
            start = b;
        }
        return count;
    }

    static List<Word> ByLines(List<Word> words, Dictionary<Word, Box> boxes)
    {
        var lines = new List<List<Word>>();
        Box first = default;
        foreach (var word in words.OrderByDescending(w => boxes[w].Middle))
        {
            var middle = boxes[word].Middle;
            if (lines.Count > 0 && middle > first.Bottom && middle < first.Top) { lines[^1].Add(word); continue; }
            first = boxes[word];
            lines.Add(new List<Word> { word });
        }
        return lines.SelectMany(line => line.OrderBy(w => boxes[w].Left)).ToList();
    }

    readonly struct Box
    {
        public readonly double Left, Right, Bottom, Top;
        public double Height => Top - Bottom;
        public double Middle => (Top + Bottom) / 2;

        public Box(Word word)
        {
            var box = word.BoundingBox;
            (Left, Right, Bottom, Top) = (box.Left, box.Right, box.Bottom, box.Top);
            if (Height < 0.01) Top = Bottom + Math.Max(0.01, Math.Abs(word.Letters[0].PointSize) * 0.7); // some fonts do not say how tall their letters are
        }
    }

    /// <summary>
    /// Drops the pieces of text (letters drawn one after another) whose every letter is already there. Letter by letter would be wrong: where two different
    /// texts overlap, as in some scans with two layers of OCR, a word would lose those that happen to match.
    /// </summary>
    static IReadOnlyList<Letter> Unique(IReadOnlyList<Letter> letters)
    {
        // Places of the letters kept: a chain of indexes for each cell of a grid
        var heads = new Dictionary<long, int>(letters.Count);
        var next = new int[letters.Count];
        List<Letter>? kept = null;
        var afterCopy = false;
        for (int start = 0, end; start < letters.Count; start = end)
        {
            end = start + 1;
            while (end < letters.Count && Follows(letters[end - 1], letters[end])) end++;

            // A space goes only with the copy it belongs to: another text underneath may need it to keep its words apart
            var copy = afterCopy || !string.IsNullOrWhiteSpace(letters[start].Value);
            for (var i = start; i < end && copy; i++) copy = IsThere(letters, i, heads, next);
            afterCopy = copy;
            if (copy)
            {
                kept ??= letters.Take(start).ToList();
                continue;
            }
            for (var i = start; i < end; i++)
            {
                kept?.Add(letters[i]);
                if (!Place(letters[i], out var x, out var y, out _, out var cell)) continue;
                var key = Key(letters[i].Value, cell, (long)Math.Floor(x / cell), (long)Math.Floor(y / cell));
                next[i] = heads.TryGetValue(key, out var head) ? head : -1;
                heads[key] = i;
            }
        }
        return kept ?? letters;
    }

    /// <summary>The second letter goes on with the word of the first.</summary>
    static bool Follows(Letter a, Letter b)
    {
        if (string.IsNullOrWhiteSpace(a.Value) || string.IsNullOrWhiteSpace(b.Value)) return false;
        var gap = Math.Max(Math.Abs(a.Width), Math.Abs(a.PointSize)) * 0.3;
        return Math.Abs(b.StartBaseLine.X - a.EndBaseLine.X) <= gap && Math.Abs(b.StartBaseLine.Y - a.EndBaseLine.Y) <= gap;
    }

    static bool IsThere(IReadOnlyList<Letter> letters, int index, Dictionary<long, int> heads, int[] next)
    {
        var letter = letters[index];
        if (!Place(letter, out var x, out var y, out var near, out var cell)) return false;
        // The copies are on the same line: drawn a bit lower (a shadow) they come out as words of their own, not letter by letter
        for (var column = (long)Math.Floor((x - near) / cell); column <= (long)Math.Floor((x + near) / cell); column++)
            for (var row = (long)Math.Floor((y - near) / cell); row <= (long)Math.Floor((y + near) / cell); row++)
            {
                if (!heads.TryGetValue(Key(letter.Value, cell, column, row), out var i)) continue;
                for (; i >= 0; i = next[i])
                    if (letters[i].Value == letter.Value && Math.Abs(letters[i].StartBaseLine.X - x) <= near && Math.Abs(letters[i].StartBaseLine.Y - y) <= near * 0.25) return true;
            }
        return false;
    }

    static bool Place(Letter letter, out double x, out double y, out double near, out double cell)
    {
        x = letter.StartBaseLine.X;
        y = letter.StartBaseLine.Y;
        near = Math.Max(Math.Abs(letter.Width) * 0.3, Math.Abs(letter.PointSize) * 0.05); // two letters of a word («ll») are a whole letter apart
        cell = near > 0 && near < 1e6 ? Math.Pow(2, Math.Ceiling(Math.Log2(near)) + 3) : 0; // the copies have the same size, so the same grid
        return cell > 0 && Math.Abs(x) < 1e9 && Math.Abs(y) < 1e9;
    }

    static long Key(string value, double cell, long column, long row) => ((long)HashCode.Combine(value, cell) << 32) ^ (column * 73856093) ^ (row * 19349663);
}
