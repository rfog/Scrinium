using System.Text;
using Scrinium.Search.Extraction;
using Xunit;

/// <summary>The switch is one for the process, and every server the other tests start sets it.</summary>
[CollectionDefinition("LaminaText", DisableParallelization = true)]
public sealed class LaminaTextCollection { }

/// <summary>The text of a PDF with LaminaPDF, and PdfPig when it is off, missing or cannot read the document.</summary>
[Collection("LaminaText")]
public sealed class LaminaTextTests : IDisposable
{
    readonly TimeSpan _limit = LaminaText.StallLimit;

    public LaminaTextTests() => LaminaText.Enabled = true;

    public void Dispose()
    {
        LaminaText.Enabled = false;
        LaminaText.StallLimit = _limit;
        LaminaText.ResetForTests();
    }

    /// <summary>A one-page PDF: <paramref name="content"/> with a Helvetica /F1, plus the extra resources and objects (numbered from 6).</summary>
    internal static byte[] Pdf(string content, string font = "/Encoding /WinAnsiEncoding", string resources = "", params string[] extra)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> {resources} >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica {font} >>",
        };
        objects.AddRange(extra);
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append(offset.ToString("D10")).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    static string Lamina(byte[] pdf)
    {
        Assert.True(LaminaText.Available, "falta la biblioteca nativa de LaminaPDF para esta plataforma");
        using var stream = new MemoryStream(pdf);
        var pages = LaminaText.TryReadPages(stream, "prueba.pdf", CancellationToken.None);
        Assert.NotNull(pages);
        return string.Join("\n", pages);
    }

    [Fact]
    public void MacRomanTextComesOutRight() =>
        Assert.Contains("León, Doña", Lamina(Pdf("BT /F1 14 Tf 40 700 Td (Le\\227n, Do\\226a) Tj ET", "/Encoding /MacRomanEncoding")));

    [Fact]
    public void AWordCutAtTheEndOfALineIsJoined() =>
        Assert.Contains("biblioteca municipal", Lamina(Pdf("BT /F1 14 Tf 14 TL 40 700 Td (Abre hoy la nueva gran biblio-) Tj T* (teca municipal de la ciudad) Tj ET")));

    /// <summary>The gradients Chrome and Edge write for a web page: LaminaPDF never came back from this page until 0.6.0.</summary>
    [Fact]
    public void AGradientWithNestedConditionalsEnds()
    {
        const string function =
            "{pop dup 0 le {pop 0 0 0 0 0} if dup dup 0 gt exch 1 le and { dup .47099999 le { dup .22499999 le { dup .081 le { 0 sub 0 exch 0 exch 0 exch " +
            ".160493836 mul }{ dup .155000001 le { .081 sub 0 exch 0 exch 0 exch .48648646 mul .013 add }{ .155000001 sub 0 exch 0 exch 0 exch .78571439 mul .049 " +
            "add } ifelse } ifelse }{ dup .35299999 le { dup .28999999 le { .22499999 sub 0 exch 0 exch 0 exch 1.09230769 mul .104 add }{ .28999999 sub 0 exch 0 " +
            "exch 0 exch 1.33333361 mul .175 add } ifelse }{ dup .412 le { .35299999 sub 0 exch 0 exch 0 exch 1.5762707 mul .259 add }{ .412 sub 0 exch 0 exch 0 " +
            "exch 1.66101718 mul .352 add } ifelse } ifelse } ifelse }{ dup .70999998 le { dup .588 le { dup .52900004 le { .47099999 sub 0 exch 0 exch 0 exch " +
            "1.7241366 mul .45 add }{ .52900004 sub 0 exch 0 exch 0 exch 1.66101801 mul .55 add } ifelse }{ dup .64699996 le { .588 sub 0 exch 0 exch 0 exch " +
            "1.57627225 mul .648 add }{ .64699996 sub 0 exch 0 exch 0 exch 1.33333266 mul .741 add } ifelse } ifelse }{ dup .84500003 le { dup .77499998 le { " +
            ".70999998 sub 0 exch 0 exch 0 exch 1.09230828 mul .825 add }{ .77499998 sub 0 exch 0 exch 0 exch .78571296 mul .896 add } ifelse }{ dup .91900003 le {" +
            " .84500003 sub 0 exch 0 exch 0 exch .48648667 mul .951 add }{ .91900003 sub 0 exch 0 exch 0 exch .16049403 mul .987 add } ifelse } ifelse } ifelse } " +
            "ifelse 0} if 0 gt {0 0 0 1} if dup abs 0.00001 lt{ pop pop pop pop 0 0 0 }{ dup 3 1 roll div 4 1 roll dup 3 1 roll div 4 1 roll div 3 1 roll} ifelse }";
        LaminaText.StallLimit = TimeSpan.FromSeconds(10);
        var text = Lamina(Pdf("BT /F1 14 Tf 40 700 Td (Antes) Tj ET /Pattern cs /P1 scn 0 0 200 200 re f", "", "/Pattern << /P1 6 0 R >>",
            "<< /Type /Pattern /PatternType 2 /Shading << /ShadingType 1 /ColorSpace /DeviceRGB /Domain [-3.0634527 1.00797558 -2.2946429 .0029761791] /Function 7 0 R >> >>",
            $"<< /FunctionType 4 /Domain [-3.0634527 1.00797558 -2.2946429 .0029761791] /Range [0 1 0 1 0 1] /Length {function.Length} >>\nstream\n{function}\nendstream"));
        Assert.Contains("Antes", text);
    }

    [Fact]
    public void WhatLaminaCannotReadGoesToPdfPig()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("esto no es un PDF"));
        Assert.Null(LaminaText.TryReadPages(stream, "roto.pdf", CancellationToken.None));
        Assert.ThrowsAny<Exception>(() => new PdfTextExtractor().Extract(stream, "roto.pdf"));
    }

    /// <summary>The text layer of some scans leaves less than 0.18 of the font size between words: LaminaPDF took it as no space until 0.6.0.</summary>
    [Fact]
    public void NarrowGapsBetweenWordsAreSpaces() => Assert.Contains("bois furent etablis sur le sol suivant", Lamina(TightLines(160)));

    /// <summary>Tighter ones (under 0.08) still come out stuck together, as in some facsimiles of Verne.</summary>
    [Fact]
    public void WordsThatComeOutStuckTogetherGoToPdfPig()
    {
        using var stream = new MemoryStream(TightLines(70));
        Assert.Null(LaminaText.TryReadPages(stream, "pegado.pdf", CancellationToken.None));
        Assert.True(LaminaText.InUse);
    }

    static byte[] TightLines(int gap)
    {
        var line = "[(" + string.Join($") -{gap} (", "bois furent etablis sur le sol suivant".Split(' ')) + ")] TJ T* ";
        return Pdf("BT /F1 14 Tf 14 TL 40 700 Td " + string.Concat(Enumerable.Repeat(line, 8)) + "ET");
    }

    [Fact]
    public void AFewLongWordsAreNotWordsStuckTogether() =>
        Assert.False(LaminaText.WordsRunTogether(new[] { string.Join(" ", Enumerable.Repeat("biblioteca", 400)) + " electroencefalografista electroencefalografista electroencefalografista" }));

    [Fact]
    public void ADocumentThatNeverEndsDoesNotHoldTheIndex()
    {
        LaminaText.StallLimit = TimeSpan.FromMilliseconds(300);
        using var release = new ManualResetEventSlim();
        Assert.Null(LaminaText.Guarded<IReadOnlyList<string>>(_ => { release.Wait(); return null; }, "infinito.pdf", CancellationToken.None));
        Assert.False(LaminaText.InUse);
        using var stream = new MemoryStream(Pdf("BT /F1 14 Tf 40 700 Td (Biblioteca) Tj ET"));
        Assert.Contains("Biblioteca", new PdfTextExtractor().Extract(stream, "otro.pdf"));
        release.Set();
    }

    [Fact]
    public void CancellingStopsBetweenPages()
    {
        using var cancel = new CancellationTokenSource(300);
        Assert.Throws<OperationCanceledException>(() => LaminaText.Guarded<IReadOnlyList<string>>(progress => { while (true) { Thread.Sleep(20); progress.Step(); } }, "largo.pdf", cancel.Token));
        Assert.True(LaminaText.InUse);
    }

    /// <summary>Every decoded picture stayed until the document was closed: the OCR of a scan of 116 pages reached 5 GB.</summary>
    [Fact]
    public void PicturesOfPagesAlreadyDrawnAreNotKept()
    {
        const int pages = 12, side = 2800; // 23 MB each, decoded
        var file = Path.Combine(Path.GetTempPath(), "scrinium-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            File.WriteAllBytes(file, PicturePdf(pages, side));
            using var drawn = LaminaPages.Open(file, CancellationToken.None);
            Assert.NotNull(drawn);
            Assert.Equal(side, drawn.Draw(0, side, CancellationToken.None).Width); // at its size: a picture that is shrunk was never kept
            var before = PrivateBytes();
            for (var i = 1; i < pages; i++) drawn.Draw(i, side, CancellationToken.None);
            var grown = (PrivateBytes() - before) >> 20;
            Assert.True(grown < 120, "ha crecido " + grown + " MB");
        }
        finally { File.Delete(file); }
    }

    static long PrivateBytes()
    {
        GC.Collect(2, GCCollectionMode.Aggressive, true, true); // the drawings themselves are not what is measured
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.PrivateMemorySize64;
    }

    /// <summary>Pages with a square picture each, all different.</summary>
    static byte[] PicturePdf(int pages, int side)
    {
        using var pdf = new MemoryStream();
        var offsets = new List<long>();
        void Write(string text) => pdf.Write(Encoding.Latin1.GetBytes(text));
        void Object(string body, byte[] data = null)
        {
            offsets.Add(pdf.Position);
            Write(offsets.Count + " 0 obj\n" + body);
            if (data != null) { Write("\nstream\n"); pdf.Write(data); Write("\nendstream"); }
            Write("\nendobj\n");
        }
        Write("%PDF-1.4\n");
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object("<< /Type /Pages /Count " + pages + " /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => 3 + i * 3 + " 0 R")) + "] >>");
        const string content = "q 500 0 0 500 0 0 cm /Im0 Do Q";
        for (var i = 0; i < pages; i++)
        {
            Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 500] /Contents {4 + i * 3} 0 R /Resources << /XObject << /Im0 {5 + i * 3} 0 R >> >> >>");
            Object($"<< /Length {content.Length} >>", Encoding.ASCII.GetBytes(content));
            var pixels = new byte[side * side * 3];
            Array.Fill(pixels, (byte)(20 * i + 10));
            using var packed = new MemoryStream();
            using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, true)) zlib.Write(pixels);
            Object($"<< /Type /XObject /Subtype /Image /Width {side} /Height {side} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {packed.Length} >>", packed.ToArray());
        }
        var xref = pdf.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Write(offset.ToString("D10") + " 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    [Fact]
    public void ItIsOffUnlessChosen()
    {
        Assert.False(new Scrinium.Core.MachineSettings().LaminaPdfText);
        LaminaText.Enabled = false;
        using var stream = new MemoryStream(Pdf("BT /F1 14 Tf 40 700 Td (Texto) Tj ET"));
        Assert.Null(LaminaText.TryReadPages(stream, "a.pdf", CancellationToken.None));
    }
}
