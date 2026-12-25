using Scrinium.Search.Scan;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Scrinium.Search.Extraction;

/// <summary>The words a page of a PDF already has, and where: those of an earlier OCR, to go on with them.</summary>
internal static class PdfPageWords
{
    /// <summary>In the order they are in the page, that is the one the earlier OCR read them.</summary>
    /// <param name="page">From 0.</param>
    /// <param name="turns">Quarter turns clockwise the page as displayed needs to be upright.</param>
    /// <param name="pixelWidth">Of the page once turned: the words are in dots of that.</param>
    /// <param name="allHidden">Nothing in the page is text that is seen. Else only what has no ink is taken.</param>
    /// <param name="lineStarts">The first word of each line.</param>
    /// <returns>Empty when it has none, or it cannot be understood.</returns>
    public static List<ScanWord> Read(string path, int page, int turns, int pixelWidth, bool allHidden, out List<int> lineStarts)
    {
        List<int> starts = null;
        var words = PdfFontTolerance.Read(options =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var document = PdfDocument.Open(stream, options);
            if (page >= document.NumberOfPages) { starts = new(); return new List<ScanWord>(); }
            var read = document.GetPage(page + 1);
            return Of(read.Letters.Where(l => allHidden || l.RenderingMode == TextRenderingMode.Neither), read.Width, read.Height, turns, pixelWidth, out starts);
        });
        lineStarts = starts;
        return words;
    }

    static List<ScanWord> Of(IEnumerable<Letter> letters, double pageWidth, double pageHeight, int turns, int pixelWidth, out List<int> lineStarts)
    {
        var words = new List<ScanWord>();
        var starts = lineStarts = new List<int>();
        var scale = pixelWidth / (turns % 2 != 0 ? pageHeight : pageWidth);
        var text = new System.Text.StringBuilder();
        double left = 0, top = 0, right = 0, bottom = 0;
        int all = 0, strange = 0;
        PdfPoint? end = null;   // of the letter before
        PdfPoint start = default; // of the line
        var newLine = true;

        void Close()
        {
            if (text.Length > 0)
            {
                // The page may be a piece of a larger one, with the text of it all
                double x = (left + right) / 2, y = (top + bottom) / 2;
                if (x >= 0 && y >= 0 && x <= pixelWidth && y <= (turns % 2 != 0 ? pageWidth : pageHeight) * scale)
                {
                    if (newLine || words.Count == 0) starts.Add(words.Count);
                    newLine = false;
                    words.Add(new ScanWord { Text = text.ToString(), X = left, Y = top, Width = right - left, Height = bottom - top });
                }
            }
            text.Clear();
        }

        foreach (var letter in letters)
        {
            PdfPoint from = letter.StartBaseLine, to = letter.EndBaseLine;
            var size = letter.PointSize > 0 ? letter.PointSize : 10;
            var (ux, uy) = Direction(letter.TextOrientation, from, to);
            if (end is { } before)
            {
                double along = (from.X - before.X) * ux + (from.Y - before.Y) * uy, across = (from.Y - before.Y) * ux - (from.X - before.X) * uy;
                var back = (from.X - start.X) * ux + (from.Y - start.Y) * uy;
                if (Math.Abs(across) > size * 0.6 || along < -size && back < size) { Close(); newLine = true; start = from; }
                else if (along > size * 0.25 || along < -size) Close();
            }
            else start = from;
            end = to;
            if (string.IsNullOrWhiteSpace(letter.Value)) { Close(); continue; }
            all++;
            if (letter.Value.Any(c => char.IsControl(c) || c == '\uFFFD' || c >= '\uE000' && c <= '\uF8FF')) { strange++; continue; }

            // By the size and not by the letter: the fonts of a hidden text often have letters without a shape
            double upX = -uy * size, upY = ux * size;
            var first = text.Length == 0;
            foreach (var (x, y) in new[] { (from.X + upX * 0.75, from.Y + upY * 0.75), (to.X - upX * 0.22, to.Y - upY * 0.22) })
            {
                double seenX = x, seenY = pageHeight - y;
                var (px, py) = turns switch { 1 => (pageHeight - seenY, seenX), 2 => (pageWidth - seenX, pageHeight - seenY), 3 => (seenY, pageWidth - seenX), _ => (seenX, seenY) };
                (px, py) = (px * scale, py * scale);
                if (first) { (left, right, top, bottom) = (px, px, py, py); first = false; }
                else (left, right, top, bottom) = (Math.Min(left, px), Math.Max(right, px), Math.Min(top, py), Math.Max(bottom, py));
            }
            text.Append(letter.Value.Normalize(System.Text.NormalizationForm.FormC));
        }
        Close();
        if (strange * 4 <= all) return words;
        starts.Clear();
        return new List<ScanWord>(); // it says which shapes it draws, but not which letters they are
    }

    /// <summary>Where the line goes.</summary>
    static (double X, double Y) Direction(TextOrientation orientation, PdfPoint from, PdfPoint to)
    {
        double x = to.X - from.X, y = to.Y - from.Y, length = Math.Sqrt(x * x + y * y);
        return orientation switch
        {
            TextOrientation.Horizontal => (1, 0), TextOrientation.Rotate90 => (0, -1), TextOrientation.Rotate180 => (-1, 0), TextOrientation.Rotate270 => (0, 1),
            _ => length > 0 ? (x / length, y / length) : (1, 0),
        };
    }
}
