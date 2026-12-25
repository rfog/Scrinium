using System.Runtime.ExceptionServices;
using System.Text;
using UglyToad.PdfPig;

namespace Scrinium.Search.Extraction;

public sealed class PdfTextExtractor : ICancellableTextExtractor
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".pdf" };

    /// <summary>Finds pages containing a literal phrase in the PDF text layer, using one-based page numbers.</summary>
    public static IReadOnlyList<int> FindPages(string path, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<int>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var pages = ReadPages(stream, Path.GetFileName(path), CancellationToken.None);
        return Enumerable.Range(1, pages.Count).Where(n => pages[n - 1].Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public string Extract(Stream stream, string fileName) => Extract(stream, fileName, CancellationToken.None);

    public string Extract(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        foreach (var page in ReadPages(stream, fileName, cancellationToken)) builder.Append(page).AppendLine();
        // Scanned PDFs without an OCR layer yield nothing; they are indexed by name only rather than failing.
        return builder.ToString();
    }

    static IReadOnlyList<string> ReadPages(Stream stream, string fileName, CancellationToken ct)
    {
        var start = stream.Position;
        var pages = LaminaText.TryReadPages(stream, fileName, ct);
        if (pages != null) return pages;
        return ReadWithPdfPig(stream, start, fileName, ct);
    }

    /// <summary>
    /// PdfPig refuses a page for things that have nothing to do with its text (a colour, a shading, a missing picture): one page must not cost the whole book.
    /// From the first one that fails the document is read tolerating damaged fonts, and a page that fails again is left empty, so the others keep their number.
    /// </summary>
    static IReadOnlyList<string> ReadWithPdfPig(Stream stream, long start, string fileName, CancellationToken ct)
    {
        PdfDocument Open(ParsingOptions? options)
        {
            stream.Position = start;
            return PdfDocument.Open(stream, options);
        }

        var texts = new List<string>();
        var lost = new List<int>();
        Exception? error = null;
        var tolerant = false;
        var document = Open(null);
        try
        {
            var count = document.NumberOfPages;
            for (var number = 1; number <= count; number++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // page.Text concatenates glyphs without separators; word segmentation keeps terms tokenizable.
                    texts.Add(string.Join(" ", PdfLetters.WordsOf(document.GetPage(number)).Select(word => word.Text)) + " ");
                }
                // A file that cannot be read now (a network folder, the cloud) must fail, or it would stay indexed with half its text
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or IOException or UnauthorizedAccessException))
                {
                    if (!tolerant)
                    {
                        tolerant = true;
                        document.Dispose();
                        document = Open(new ParsingOptions { SkipMissingFonts = true });
                        number--; // the same page again
                        continue;
                    }
                    error ??= ex;
                    lost.Add(number);
                    texts.Add("");
                }
            }
        }
        finally { document.Dispose(); }

        if (error is null) return texts;
        if (lost.Count == texts.Count) ExceptionDispatchInfo.Capture(error).Throw();
        LaminaText.Log?.Invoke($"«{fileName}»: {(lost.Count == 1 ? "no se pudo leer la página" : "no se pudieron leer las páginas")} {string.Join(", ", lost.Take(20))}{(lost.Count > 20 ? "…" : "")} de {texts.Count}; el resto, sí ({error.Message.Split('\n')[0].Trim()})");
        return texts;
    }
}
