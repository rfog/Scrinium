using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Scrinium.Search.Extraction;

/// <summary>The text layer of single pages, without reading the rest of the document.</summary>
public static class PdfPageText
{
    /// <param name="pages">One-based.</param>
    /// <param name="found">Position in <paramref name="pages"/>, its text, and whether pictures cover the page (it is a scan).</param>
    public static void Read(string path, IReadOnlyList<int> pages, Action<int, string, bool> found, CancellationToken ct) =>
        PdfFontTolerance.Read<object>(options =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var document = PdfDocument.Open(stream, options);
            for (var i = 0; i < pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (pages[i] < 1 || pages[i] > document.NumberOfPages) continue;
                var page = document.GetPage(pages[i]);
                var covered = page.GetImages().Sum(image => Math.Abs(image.Bounds.Width * image.Bounds.Height)); // some scanners cut the page in strips
                found(i, ContentOrderTextExtractor.GetText(page), covered > page.Width * page.Height * 0.7);
            }
            return null;
        });
}
