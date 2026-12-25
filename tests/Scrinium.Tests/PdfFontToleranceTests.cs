using System.Text;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Fonts;
using Xunit;

/// <summary>A TrueType font without /FirstChar made PdfPig give up on the whole document, which then stayed out of the index.</summary>
public sealed class PdfFontToleranceTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), "scrinium-font-" + Guid.NewGuid().ToString("N") + ".pdf");

    public PdfFontToleranceTests() => File.WriteAllBytes(_path, BrokenFontPdf());

    public void Dispose() { try { File.Delete(_path); } catch (IOException) { } }

    static byte[] Build(params string[] objects)
    {
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append(offset.ToString("D10")).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    static string Content(string text) => $"<< /Length {text.Length} >>\nstream\n{text}\nendstream";

    static byte[] BrokenFontPdf() => Build(
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Annots [7 0 R] /Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
        Content("BT /F1 14 Tf 40 700 Td (Titular) Tj ET BT /F2 14 Tf 40 660 Td (Biblioteca municipal abierta) Tj ET"),
        "<< /Type /Font /Subtype /TrueType /BaseFont /Verdana,Bold /Name /F1 /Encoding /WinAnsiEncoding >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /Type /Annot /Subtype /Highlight /Rect [40 655 240 680] /QuadPoints [40 680 240 680 40 655 240 655] /Contents (nota) >>");

    /// <summary>Its pages say «Primera», «Segunda» and «Tercera»; those in <paramref name="broken"/> have a colour space PdfPig refuses.</summary>
    static byte[] BrokenColourPdf(params int[] broken)
    {
        string Page(int number) => $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents {number + 5} 0 R /Resources << /Font << /F1 9 0 R >>"
            + (broken.Contains(number) ? " /ColorSpace << /C0 [12 0] >>" : "") + " >> >>";
        return Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            Page(1), Page(2), Page(3),
            Content("BT /F1 14 Tf 40 700 Td (Primera) Tj ET"), Content("BT /F1 14 Tf 40 700 Td (Segunda) Tj ET"), Content("BT /F1 14 Tf 40 700 Td (Tercera) Tj ET"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
    }

    [Fact]
    public void APageThatCannotBeReadDoesNotCostTheOthersNorTheirNumbers()
    {
        File.WriteAllBytes(_path, BrokenColourPdf(2));
        using (var document = PdfDocument.Open(_path, new ParsingOptions { SkipMissingFonts = true })) Assert.ThrowsAny<Exception>(() => document.GetPage(2));

        using var stream = File.OpenRead(_path);
        var text = new PdfTextExtractor().Extract(stream, "color.pdf");
        Assert.Contains("Primera", text);
        Assert.Contains("Tercera", text);
        Assert.Equal(new[] { 3 }, PdfTextExtractor.FindPages(_path, "Tercera"));
    }

    [Fact]
    public void ADocumentWithNoReadablePageStillFails()
    {
        File.WriteAllBytes(_path, BrokenColourPdf(1, 2, 3));
        using var stream = File.OpenRead(_path);
        Assert.ThrowsAny<Exception>(() => new PdfTextExtractor().Extract(stream, "color.pdf"));
    }

    [Theory]
    [InlineData(".pdf", 10, true)]
    [InlineData(".JPG", 10, true)]
    [InlineData(".heic", 10, true)]
    [InlineData(".jpg", 0, false)]
    [InlineData(".txt", 10, false)]
    [InlineData(".epub", 10, false)]
    public void OnlyPdfsAndPicturesWithSomethingInsideGoToTheOcr(string extension, long size, bool expected) =>
        Assert.Equal(expected, Scrinium.Search.Indexing.FolderIndexer.HasPictures(extension, size));

    [Fact]
    public void TheSampleReallyHasTheFontPdfPigRefuses()
    {
        using var document = PdfDocument.Open(_path);
        Assert.Throws<InvalidFontFormatException>(() => document.GetPage(1).GetWords().ToList());
    }

    [Fact]
    public void ADamagedFontDoesNotCostTheTextOfTheDocument()
    {
        using var stream = File.OpenRead(_path);
        var text = new PdfTextExtractor().Extract(stream, "roto.pdf");
        Assert.Contains("Biblioteca", text);
    }

    [Fact]
    public void FindingPagesAndReadingAnnotationsAlsoTolerateIt()
    {
        Assert.Equal(new[] { 1 }, PdfTextExtractor.FindPages(_path, "municipal"));
        // PdfNotesSmoke, referenced by these tests, also compiles PdfAnnotations: the one wanted is the one in Scrinium.Search
        var annotations = typeof(PdfTextExtractor).Assembly.GetType("Scrinium.Search.Extraction.PdfAnnotations", true);
        var notes = (System.Collections.IEnumerable)annotations.GetMethod("Read").Invoke(null, new object[] { _path });
        var note = Assert.Single(notes.Cast<object>());
        Assert.Contains("Biblioteca", (string)note.GetType().GetProperty("Quote").GetValue(note));
    }
}
