using System.Text;
using PdfSharp.Pdf.IO;
using Scrinium.Search.Scan;
using Xunit;

/// <summary>«OCR a PDF» rebuilds a PDF as MRC pages only when it is nothing but scanned pictures; any text, drawing, link or form keeps the original pages.</summary>
public sealed class ScannedPdfTests : IDisposable
{
    readonly List<string> _files = new List<string>();

    public void Dispose() { foreach (var f in _files) try { File.Delete(f); } catch (IOException) { } }

    /// <param name="content">The page's content stream; the image is /Im0.</param>
    string Pdf(string content, double pageW, double pageH, int imageW, int imageH, string pageExtra = "", string catalogExtra = "", string extraObject = "<< >>")
    {
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R " + catalogExtra + " >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pageW} {pageH}] /Contents 4 0 R /Resources << /XObject << /Im0 5 0 R >> /Font << /F1 6 0 R >> >> {pageExtra} >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {imageW} /Height {imageH} /ColorSpace /DeviceGray /BitsPerComponent 8 /Length 1 >>\nstream\n\0\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            extraObject,
        };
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
        var path = Path.Combine(Path.GetTempPath(), "scrinium-scanned-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf.ToString()));
        _files.Add(path);
        return path;
    }

    const string OnlyThePicture = "q 595 0 0 842 0 0 cm /Im0 Do Q";

    [Fact]
    public void APageThatOnlyDrawsItsPictureIsAScan()
    {
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339)));
        // Scanners also clip and set colours around the picture
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf("q 0 0 595 842 re W n 0 g " + OnlyThePicture + " Q", 595, 842, 1654, 2339)));
    }

    [Fact]
    public void TextDrawingLinksAndFormsAreNotAScan()
    {
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture + " BT /F1 12 Tf 40 700 Td (ya tiene texto) Tj ET", 595, 842, 1654, 2339)));
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture + " 0 0 10 10 re f", 595, 842, 1654, 2339)));
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, pageExtra: "/Annots [<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] >>]")));
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, catalogExtra: "/AcroForm << /Fields [<< /T (nombre) /FT /Tx >>] >>")));
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, catalogExtra: "/AcroForm << /Fields [] /XFA (x) >>")));
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, catalogExtra: "/Outlines << /Type /Outlines /First 7 0 R /Last 7 0 R /Count 1 >>")));
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf("", 595, 842, 1654, 2339))); // an empty page has nothing to rebuild
    }

    const string Marks = " 1.2 w 562 12 m 562 273 l S q 120 0 0 17 384 810 cm BI /W 1 /H 1 /IM true /BPC 1 /F [ /AHx ] ID 00> EI Q";

    /// <summary>A thesis read by Acrobat, that drew the edges of the sheets as lines: 156 of its 178 pages were left as they were, and with their text twice.</summary>
    [Fact]
    public void TheLinesAcrobatDrawsOverAScanDoNotMatter()
    {
        const string hidden = " BT 3 Tr /F1 12 Tf 40 700 Td (oculto) Tj ET";
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture + Marks + hidden, 595, 842, 1654, 2339)));
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture + string.Concat(Enumerable.Repeat(" 0 0 m 9 9 l S", 60)), 595, 842, 1654, 2339))); // a drawing
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf("q 300 0 0 400 0 0 cm /Im0 Do Q" + Marks, 595, 842, 1654, 2339))); // beside a picture
    }

    [Fact]
    public void TheOldTextGoesWithoutTouchingWhatAcrobatDrew()
    {
        var path = Pdf(OnlyThePicture + Marks + " BT 3 Tr /F1 12 Tf 40 700 Td (oculto) Tj ET", 595, 842, 1654, 2339);
        var saved = path + ".pdf";
        _files.Add(saved);
        using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Modify)) { ScannedPdf.RemoveHiddenText(document.Pages[0]); document.Save(saved); }
        using var after = PdfReader.Open(saved, PdfDocumentOpenMode.Import);
        var content = Encoding.Latin1.GetString(after.Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue);
        Assert.Contains("ID 00> EI Q", content);
        Assert.DoesNotContain("oculto", content);
    }

    const string Words = "BT /F1 12 Tf 40 700 Td (ya tiene texto) Tj ET";

    /// <summary>Two magazines of the user, scanned and with the text of an earlier OCR, were neither asked about nor compressed, and got their text twice.</summary>
    [Fact]
    public void TheHiddenTextOfAnEarlierOcrIsStillAScan()
    {
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture + " BT 3 Tr /F1 12 Tf 40 700 Td (oculto) Tj ET", 595, 842, 1654, 2339))); // no ink
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf("/P <</MCID 0>> BDC " + Words + " EMC " + OnlyThePicture, 595, 842, 1654, 2339))); // under the picture
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(Words + " q 0 842 -595 0 595 0 cm /Im0 Do Q", 595, 842, 1654, 2339))); // a picture turned a quarter
    }

    /// <summary>The same magazines: «/Outlines 9 0 R» with that object null, or missing, are no bookmarks.</summary>
    [Fact]
    public void BookmarksThatAreANullObjectAreNone()
    {
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, catalogExtra: "/Outlines 7 0 R", extraObject: "null")));
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, catalogExtra: "/Outlines 9 0 R")));
    }

    [Fact]
    public void TextThatIsSeenIsNotAScan()
    {
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf("q 3 Tr Q " + OnlyThePicture + " " + Words, 595, 842, 1654, 2339))); // the mode ended with its Q
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf(Words + " q 300 0 0 400 0 0 cm /Im0 Do Q", 595, 842, 1654, 2339))); // the picture covers a part
        Assert.False(ScannedPdf.OnlyScannedPages(Pdf("BT 3 Tr /F1 12 Tf (oculto) Tj ET", 595, 842, 1654, 2339))); // no picture at all
    }

    [Fact]
    public void TheOldTextGoesAndThePictureStays()
    {
        var path = Pdf(Words + " " + OnlyThePicture + " BT 3 Tr /F1 12 Tf [(uno) 20 (dos)] TJ (tres) ' ET", 595, 842, 1654, 2339);
        var saved = path + ".pdf";
        _files.Add(saved);
        using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
        {
            ScannedPdf.RemoveHiddenText(document.Pages[0]);
            document.Save(saved);
        }
        using var after = PdfReader.Open(saved, PdfDocumentOpenMode.Import);
        var content = PdfSharp.Pdf.Content.ContentReader.ReadContent(after.Pages[0]).OfType<PdfSharp.Pdf.Content.Objects.COperator>().Select(op => op.Name).ToList();
        Assert.Contains("Do", content);
        Assert.DoesNotContain("Tj", content);
        Assert.DoesNotContain("TJ", content);
        Assert.DoesNotContain("'", content);
        Assert.True(ScannedPdf.OnlyScannedPages(after));
    }

    /// <summary>A magazine of the user, 164 scanned pages with an empty form, was not rebuilt on the Mac.</summary>
    [Fact]
    public void AnEmptyFormDoesNotMakeItAForm()
    {
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, catalogExtra: "/AcroForm << /DA (/Helv 0 Tf 0 g ) /Fields [] >>")));
        Assert.True(ScannedPdf.OnlyScannedPages(Pdf(OnlyThePicture, 595, 842, 1654, 2339, catalogExtra: "/AcroForm << >>")));
    }

    /// <summary>PdfDocument.Outlines adds an outline to a document without one, and that failed in the same magazine: looking must not change the document.</summary>
    [Fact]
    public void LookingAtAPdfAddsNothingToIt()
    {
        using var document = PdfReader.Open(Pdf(OnlyThePicture, 595, 842, 1654, 2339), PdfDocumentOpenMode.Import);
        Assert.True(ScannedPdf.OnlyScannedPages(document));
        Assert.False(document.Internals.Catalog.Elements.ContainsKey("/Outlines"));
    }

    [Fact]
    public void ALowResolutionScanIsRenderedAt300Dpi()
    {
        using var document = PdfReader.Open(Pdf(OnlyThePicture, 595, 842, 1654, 2339), PdfDocumentOpenMode.Import);
        var dpi = ScannedPdf.RenderDpi(document.Pages[0], 4000, out var known);
        Assert.True(known);
        Assert.Equal(300, dpi, 0);
    }

    [Fact]
    public void APosterSizedPageAt72DpiIsTakenAsAnA4Sheet()
    {
        // Letter.pdf in the user's Inbox: a photo of a letter stored as a 1741 x 2540 pt page at 72 dpi
        using var document = PdfReader.Open(Pdf("q 1741 0 0 2540 0 0 cm /Im0 Do Q", 1741, 2540, 1741, 2540), PdfDocumentOpenMode.Import);
        var dpi = ScannedPdf.RenderDpi(document.Pages[0], 4000, out var known);
        Assert.False(known);
        Assert.Equal(72 * 300 / (2540 / 11.69), dpi, 1); // 300 dpi on an A4 sheet: 2540 px become about 3507
    }

    [Fact]
    public void NoPageGoesPastTheLongestSide()
    {
        using var document = PdfReader.Open(Pdf(OnlyThePicture, 595, 842, 4000, 5660), PdfDocumentOpenMode.Import); // about 480 dpi
        var dpi = ScannedPdf.RenderDpi(document.Pages[0], 4000, out _);
        Assert.Equal(4000 / (842 / 72.0), dpi, 1);
    }
}
