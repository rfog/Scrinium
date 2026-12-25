using System.Text;
using LaminaPdf;
using PdfSharp.Drawing;
using Scrinium.Ai;
using Scrinium.Feeds;
using Scrinium.Ocr;
using Scrinium.Search.Extraction;
using UglyToad.PdfPig.Content;
using Xunit;
using Pig = UglyToad.PdfPig;

/// <summary>Translating a PDF in its place: what is read as a paragraph, and that only the text changes.</summary>
public sealed class PdfRewriterTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-rewrite-" + Guid.NewGuid().ToString("N"));
    public PdfRewriterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    string Source => Path.Combine(_dir, "a.pdf");
    string Target => Path.Combine(_dir, "b.pdf");

    const string Fonts = "/F1 5 0 R /F2 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >> ";

    PdfRewriter Open(string content, string page = null, string resources = "", params string[] more)
    {
        var bytes = Encoding.Latin1.GetString(LaminaTextTests.Pdf(content, "/Encoding /WinAnsiEncoding", resources, more));
        bytes = bytes.Replace("/F1 5 0 R", Fonts);
        if (page != null) bytes = bytes.Replace("/Type /Page /Parent", "/Type /Page " + page + " /Parent");
        // The objects are not where the table says any more
        var table = bytes.LastIndexOf("\nxref\n", StringComparison.Ordinal) + 1;
        var places = System.Text.RegularExpressions.Regex.Matches(bytes[..table], @"(?<=\n)\d+ 0 obj").Select(m => m.Index.ToString("D10") + " 00000 n \n");
        bytes = bytes[..table] + "xref\n0 " + (places.Count() + 1) + "\n0000000000 65535 f \n" + string.Concat(places) + bytes[bytes.IndexOf("trailer", table, StringComparison.Ordinal)..];
        bytes = System.Text.RegularExpressions.Regex.Replace(bytes, @"startxref\n\d+", "startxref\n" + table);
        File.WriteAllBytes(Source, Encoding.Latin1.GetBytes(bytes));
        return PdfRewriter.Read(Source);
    }

    static string Text(double x, double y, params string[] lines) => "BT /F1 10 Tf 12 TL " + x + " " + y + " Td " + string.Join(" T* ", lines.Select(l => "(" + l + ") Tj")) + " ET ";

    List<Word> Words() { using var pdf = Pig.PdfDocument.Open(Target); return pdf.GetPage(1).GetWords().ToList(); }
    string Result() => string.Join(" ", Words().Select(w => w.Text));
    static Word At(List<Word> words, string text) => Assert.Single(words, w => w.Text == text);

    static readonly string[] First = { "The first column begins here and it goes on", "for some lines until it comes to its end." }, Second = { "The second column is beside it, and has its", "own words that must not be mixed with those." };

    [Fact]
    public void EachColumnIsReadApartAndStaysInItsPlace()
    {
        // Line by line across both columns, the way some programs write them
        var pdf = Open("BT /F1 10 Tf 40 700 Td (" + First[0] + ") Tj 280 0 Td (" + Second[0] + ") Tj -280 -12 Td (" + First[1] + ") Tj 280 0 Td (" + Second[1] + ") Tj ET 1 0 0 RG 40 500 100 50 re S");
        Assert.True(pdf.CanChange);
        Assert.Equal(new[] { string.Join(" ", First), string.Join(" ", Second) }, pdf.Segments);

        Assert.Equal(new PdfRewriter.Outcome(2, 0, 0), pdf.Write(Target, new[] { "Primera columna traducida", "Segunda columna, aparte" }, "Traducido"));
        var words = Words();
        Assert.Equal("Primera columna traducida Segunda columna, aparte", string.Join(" ", words.Select(w => w.Text)));
        Assert.InRange(At(words, "Primera").BoundingBox.Left, 39, 42);
        Assert.InRange(At(words, "Segunda").BoundingBox.Left, 319, 322);
        Assert.InRange(At(words, "Segunda").BoundingBox.Bottom, 695, 701);
        using var read = Pig.PdfDocument.Open(Target);
        Assert.Contains("Traducido", read.Information.Keywords);
        Assert.NotEmpty(read.GetPage(1).Paths); // the drawing stays
    }

    [Fact]
    public void ParagraphsAreToldByTheirIndentAndCutWordsJoined()
    {
        var pdf = Open(Text(40, 700, "This paragraph has a word that was cut at the li-", "brary door, and it ends here in this same line.") + Text(55, 676, "Another one begins with an indent and goes on")
            + Text(40, 664, "with a second line that is as long as the others."));
        Assert.Equal(2, pdf.Segments.Count);
        Assert.Contains("the library door", pdf.Segments[0]);
        Assert.StartsWith("Another one", pdf.Segments[1]);
    }

    [Fact]
    public void ChangesOfLetterInsideAParagraphHaveMarksAndKeepTheirPlace()
    {
        var pdf = Open("BT /F1 10 Tf 40 700 Td (He read ) Tj 1 0 0 rg (the great book ) Tj 0 g (in a single night.) Tj ET");
        Assert.Equal("He read ⟦0⟧the great book ⟦1⟧in a single night.", pdf.Segments.Single().Replace(" ⟦", "⟦").Replace("⟦0⟧", " ⟦0⟧").Replace("⟦1⟧", " ⟦1⟧"));
        pdf.Write(Target, new[] { "En una noche leyó ⟦0⟧el gran libro ⟦1⟧entero." });
        using var read = Pig.PdfDocument.Open(Target);
        var letters = read.GetPage(1).Letters;
        Assert.Equal("elgranlibro", string.Concat(letters.Where(l => l.Color.ToRGBValues().r > 0.9).Select(l => l.Value.Trim())));
        Assert.DoesNotContain("⟦", string.Concat(letters.Select(l => l.Value)));
    }

    [Fact]
    public void WhatThePageLeavesOnDoesNotReachTheNewText()
    {
        // As Chrome prints: the page is turned over and made smaller without ever going back; and a letter spacing is left on
        var pdf = Open(".5 0 0 -.5 0 842 cm BT /F1 20 Tf 9 Tc 1 0 0 -1 80 284 Tm (Good morning to everybody) Tj ET");
        pdf.Write(Target, new[] { "Buenos días a todos" });
        var words = Words();
        Assert.Equal("Buenos días a todos", string.Join(" ", words.Select(w => w.Text)));
        var box = At(words, "Buenos").BoundingBox;
        Assert.InRange(box.Left, 39, 42);
        Assert.InRange(box.Bottom, 698, 701);
        Assert.InRange(box.Height, 5, 12);
        // A «Q» too many, and a «q» too few
        Open("Q q q 3 0 0 3 0 0 cm " + Text(20, 200, "Good morning to everybody")).Write(Target, new[] { "Buenos días a todos" });
        Assert.InRange(At(Words(), "Buenos").BoundingBox.Left, 59, 62);
    }

    [Fact]
    public void AKeptParagraphAndAPageNumberStay()
    {
        var pdf = Open(Text(40, 700, "This one is not translated at all.") + "BT /F1 10 Tf 40 600 Td [(This one is translated) -9000 (27)] TJ ET");
        Assert.Equal(2, pdf.Segments.Count); // the number has nothing to translate
        pdf.Write(Target, new[] { null, "Este sí" });
        Assert.Equal("This one is not translated at all. Este sí 27", Result());
        Assert.InRange(At(Words(), "27").BoundingBox.Left, 224, 226);
    }

    [Fact]
    public void ALongerTranslationIsMadeToFit()
    {
        var pdf = Open(Text(40, 700, First) + Text(40, 670, "The next text is just below and must stay clear."));
        var longer = "La primera columna empieza aquí y continúa durante bastantes más líneas de las que tenía el original, porque la traducción es considerablemente más larga que él.";
        pdf.Write(Target, new[] { longer, "El siguiente" });
        var words = Words();
        Assert.True(words.Where(w => w.BoundingBox.Bottom > 681).Count() > 15);
        Assert.All(words.Where(w => w.Text != "El" && w.Text != "siguiente"), w => Assert.True(w.BoundingBox.Bottom > 679, w.Text + " " + w.BoundingBox.Bottom));
        Assert.All(words, w => Assert.True(w.BoundingBox.Right < 300, w.Text));
    }

    [Fact]
    public void EachCellOfATableIsATextAndKeepsItsRow()
    {
        // No rules, one cell in two lines, and a column whose words are too short to tell
        var pdf = Open(Text(40, 700, "Scurvy", "Snow blindness", "", "Frostbite", "Fever") + Text(180, 700, "Lack of fresh food", "Light on the white ice of the whole", "northern sea", "Extreme cold", "Bad water")
            + Text(400, 700, "12", "7", "", "35", "4"));
        Assert.Equal(new[] { "Bad water", "Extreme cold", "Fever", "Frostbite", "Lack of fresh food", "Light on the white ice of the whole northern sea", "Scurvy", "Snow blindness" }, pdf.Segments.Order(StringComparer.Ordinal));
        var names = new Dictionary<string, string> { ["Scurvy"] = "Escorbuto", ["Snow blindness"] = "Ceguera", ["Frostbite"] = "Congelación", ["Fever"] = "Fiebre", ["Bad water"] = "Aguas" };
        pdf.Write(Target, pdf.Segments.Select(s => names.GetValueOrDefault(s)).ToList());
        var words = Words();
        foreach (var (word, y) in new[] { ("Escorbuto", 700), ("Ceguera", 688), ("Congelación", 664), ("Fiebre", 652), ("Aguas", 652) }) Assert.InRange(At(words, word).BoundingBox.Bottom, y - 3, y + 1);
        Assert.InRange(At(words, "Aguas").BoundingBox.Left, 179, 182);
        Assert.InRange(At(words, "35").BoundingBox.Left, 399, 402);
    }

    [Fact]
    public void TheDotsOfAnIndexGoFromTheNewTitleToThePage()
    {
        var dots = new string('.', 60);
        var pdf = Open(Text(40, 700, "The departure of the ship " + dots + " 7", "A letter " + dots + " 19", "The dog captain " + dots + " 31"));
        Assert.Equal(new[] { "The departure of the ship", "A letter", "The dog captain" }, pdf.Segments);
        pdf.Write(Target, new[] { "La salida", "Una carta que nadie esperaba", null });
        using var read = Pig.PdfDocument.Open(Target);
        var line = read.GetPage(1).Letters.Where(l => Math.Abs(l.StartBaseLine.Y - 688) < 2).ToList();
        Assert.StartsWith("Una carta que nadie esperaba", string.Concat(line.Where(l => l.Value != ".").OrderBy(l => l.StartBaseLine.X).Select(l => l.Value)));
        var end = line.Where(l => char.IsLetter(l.Value[0])).Max(l => l.EndBaseLine.X);
        Assert.InRange(line.Where(l => l.Value == ".").Min(l => l.StartBaseLine.X), end - 0.1, end + 10);
        Assert.InRange(read.GetPage(1).Letters.Where(l => l.Value == "." && Math.Abs(l.StartBaseLine.Y - 700) < 2).Min(l => l.StartBaseLine.X), 60, 95); // a shorter title has more
    }

    [Fact]
    public void AMarkWrittenApartFromItsTextStillMakesAnItem()
    {
        // As Chrome prints a list: the marks are in the same font as the text
        var pdf = Open(Text(40, 700, "\\225", "\\225", "\\225") + Text(55, 700, "Wear warm clothes, even in summer.", "Children must be accompanied by an adult.", "The stairs are steep and there is no lift."));
        var items = new[] { "Children must be accompanied by an adult.", "The stairs are steep and there is no lift.", "Wear warm clothes, even in summer." };
        Assert.Equal(items, pdf.Segments.Order(StringComparer.Ordinal));
        // Or they are drawn
        pdf = Open("44 702 3 3 re f 44 690 3 3 re f 44 678 3 3 re f " + Text(55, 700, "Wear warm clothes, even in summer.", "Children must be accompanied by an adult.", "The stairs are steep and there is no lift."));
        Assert.Equal(items, pdf.Segments.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ATextOfSeveralLinesUsesThemBeforeGoingBeyondTheirEnd()
    {
        // The other text needs smaller letters, and this one takes them too
        var pdf = Open(Text(40, 700, "Did you know? The strongest lights could be seen from very far on a clear", "night.") + Text(40, 600, "Short text of one line and no more than that"));
        pdf.Write(Target, new[] { "¿Sabías que las luces más fuertes podían verse desde muy lejos en una noche bien clara?", "Un texto corto de una sola línea y nada más, pero más largo" });
        var words = Words().Where(w => w.BoundingBox.Bottom > 650).ToList();
        Assert.True(words.Max(w => w.BoundingBox.Right) < 375, words.Max(w => w.BoundingBox.Right).ToString());
        Assert.Contains(words, w => w.BoundingBox.Bottom is > 680 and < 692);
        Assert.InRange(words[0].Letters[0].PointSize, 8, 9.9); // or the test says nothing
    }

    [Fact]
    public void TheDotsThatAnOcrReadsInAnIndexDoNotHideIt()
    {
        var pdf = Scan([(40, 700, "The first towers"), (40, 685, "Oil, wicks and burners"), (145, 685, "..."), (40, 670, "Winters on the rock"), (40, 655, "The arrival of electricity"),
            (500, 700, "7"), (490, 685, ".. 23"), (482, 670, ".... 58"), (490, 655, "- 112")], []);
        Assert.Equal(new[] { "Oil, wicks and burners", "The arrival of electricity", "The first towers", "Winters on the rock" }, pdf.Segments.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AJustifiedLineWithWideGapsIsNotATable()
    {
        const string full = "The men went out to the ice at the first light of day";
        Open(Text(40, 700, full, "at all"));
        double right, wide;
        using (var read = Pig.PdfDocument.Open(Source)) { var letters = read.GetPage(1).Letters; right = letters.Max(l => l.EndBaseLine.X); wide = letters.Where(l => l.StartBaseLine.Y < 695).Max(l => l.EndBaseLine.X) - 40; }
        var pdf = Open(Text(40, 700, full) + Text(40, 688, "and they all went over it again") + Text(Math.Round(right - wide - 60), 688, "the sea") + FormattableString.Invariant($"BT /F1 10 Tf {right - wide:0.##} 688 Td (at all) Tj ET ") + Text(40, 676, full) + Text(40, 664, "until night."));
        Assert.Equal(full + " and they all went over it again the sea at all " + full + " until night.", pdf.Segments.Single());
    }

    [Theory]
    [InlineData("/Rotate 90", "BT /F1 10 Tf 0 1 -1 0 100 60 Tm (Read with the page turned) Tj ET")]
    [InlineData("/CropBox [30 40 500 700]", "BT /F1 10 Tf 90 300 Td (Read in a page that was cut) Tj ET")]
    [InlineData("", "BT /F1 10 Tf 0 1 -1 0 100 60 Tm (A credit that goes up the edge) Tj ET")]
    [InlineData("", "BT /F1 10 Tf .9848 .1736 -.1736 .9848 100 60 Tm (A card that is a little tilted) Tj ET")]
    public void TurnedAndCutPagesKeepThePlaceOfTheirText(string page, string content)
    {
        var pdf = Open(content, page);
        Letter before;
        using (var read = Pig.PdfDocument.Open(Source)) before = read.GetPage(1).Letters[0];
        pdf.Write(Target, new[] { "Texto nuevo" });
        using var written = Pig.PdfDocument.Open(Target);
        var letters = written.GetPage(1).Letters;
        Assert.Equal("Texto nuevo", string.Concat(letters.Select(l => l.Value)).TrimEnd());
        Assert.InRange(letters[0].StartBaseLine.X, before.StartBaseLine.X - 0.6, before.StartBaseLine.X + 0.6);
        Assert.InRange(letters[0].StartBaseLine.Y, before.StartBaseLine.Y - 0.6, before.StartBaseLine.Y + 0.6);
        double Angle(Letter l) => Math.Atan2(l.EndBaseLine.Y - l.StartBaseLine.Y, l.EndBaseLine.X - l.StartBaseLine.X);
        Assert.Equal(Angle(before), Angle(letters[0]), 0.02);
    }

    [Fact]
    public void ATextOnACurveIsNotTranslatedInPieces()
    {
        string Piece(string text, double angle, double x, double y)
        {
            double c = Math.Cos(angle * Math.PI / 180), s = Math.Sin(angle * Math.PI / 180);
            return FormattableString.Invariant($"{c:0.#####} {s:0.#####} {-s:0.#####} {c:0.#####} {x} {y} Tm ({text}) Tj ");
        }
        var pdf = Open("BT /F1 10 Tf " + Piece("CO", 60, 100, 100) + Piece("MM", 50, 108, 113) + Piece("ONS", 40, 120, 127) + "ET " + Text(40, 700, First));
        Assert.Equal(string.Join(" ", First), pdf.Segments.Single());
    }

    [Fact]
    public void AScanHasNoRealText()
    {
        var pdf = Open("BT /F1 10 Tf 3 Tr 40 700 Td (What the recognition wrote under the picture) Tj ET");
        Assert.False(pdf.CanChange);
        Assert.Empty(pdf.Segments);
    }

    /// <summary>A page with its text in a picture, and what an OCR would write under it, which can be a little out of place.</summary>
    PdfRewriter Scan((double X, double Y, string Text)[] lines, (double X, double Y, double Width, double Height)[] boxes, Func<double, double> written = null)
    {
        using (var drawn = new PdfSharp.Pdf.PdfDocument())
        {
            var page = drawn.AddPage();
            (page.Width, page.Height) = (XUnit.FromPoint(595), XUnit.FromPoint(842));
            using (var graphics = XGraphics.FromPdfPage(page))
            {
                graphics.DrawRectangle(new XSolidBrush(XColor.FromArgb(230, 230, 230)), 0, 0, 595, 842);
                foreach (var line in lines) graphics.DrawString(line.Text, new XFont("Arial", 10), XBrushes.Black, line.X, 842 - line.Y);
                foreach (var box in boxes) graphics.DrawRectangle(XBrushes.Black, box.X, 842 - box.Y - box.Height, box.Width, box.Height);
            }
            drawn.Save(Source);
        }
        RenderedImage picture;
        using (var pages = LaminaPages.Open(Source, CancellationToken.None)) picture = pages.Draw(0, 1240, CancellationToken.None);
        var gray = new char[picture.Width * picture.Height];
        for (var i = 0; i < gray.Length; i++) gray[i] = (char)picture.Rgba[i * 4];
        return Open("q 595 0 0 842 0 0 cm /Im0 Do Q " + string.Concat(lines.Select(l => FormattableString.Invariant($"BT 3 Tr /F1 10 Tf {l.X} {written?.Invoke(l.Y) ?? l.Y:0.##} Td ({l.Text}) Tj ET "))), null, "/XObject << /Im0 6 0 R >>",
            $"<< /Type /XObject /Subtype /Image /Width {picture.Width} /Height {picture.Height} /ColorSpace /DeviceGray /BitsPerComponent 8 /Length {gray.Length} >>\nstream\n" + new string(gray) + "\nendstream");
    }

    /// <summary>How dark the darkest point of a part of the page is, from its bottom left corner in points.</summary>
    byte Darkest(double left, double bottom, double right, double top)
    {
        using var pages = LaminaPages.Open(Target, CancellationToken.None);
        var picture = pages.Draw(0, 1190, CancellationToken.None);
        byte least = 255;
        for (var y = (int)((842 - top) * 2); y < (842 - bottom) * 2; y++)
            for (var x = (int)(left * 2); x < right * 2; x++) least = Math.Min(least, picture.Rgba[(y * picture.Width + x) * 4]);
        return least;
    }

    [Fact]
    public void TheTextOfAScanIsPaintedOutOfItsPictureAndWrittenAgain()
    {
        Assert.True(LaminaPages.Available, "falta la biblioteca nativa de LaminaPDF para esta plataforma");
        var pdf = Scan([(40, 700, First[0]), (40, 688, First[1]), (40, 600, "This other one is not going to be changed.")], [(40, 400, 100, 50)]);
        Assert.True(pdf.CanChange);
        Assert.Equal(1, pdf.ScannedPages);
        Assert.Equal(new[] { string.Join(" ", First), "This other one is not going to be changed." }, pdf.Segments);

        Assert.Equal(new PdfRewriter.Outcome(1, 0, 0), pdf.Write(Target, new[] { "Texto corto", null }));
        Assert.Equal("Texto corto This other one is not going to be changed.", Result()); // the old one is not found any more
        var box = At(Words(), "Texto").BoundingBox;
        Assert.InRange(box.Left, 38, 42);
        Assert.InRange(box.Bottom, 697, 702);
        Assert.InRange(box.Height, 5.5, 9);
        Assert.InRange(Darkest(40, 696, 90, 710), 0, 90);      // the new text
        Assert.InRange(Darkest(120, 684, 300, 712), 205, 235); // the paper, where the old one was
        Assert.InRange(Darkest(40, 598, 200, 610), 0, 90);     // what was left
        Assert.InRange(Darkest(60, 410, 120, 440), 0, 20);     // and the drawing
    }

    [Fact]
    public void AnOcrThatDriftsAwayFromItsPictureIsPutBack()
    {
        var lines = Enumerable.Range(0, 40).Select(i => (40.0, 780.0 - i * 12, "Line of the page that says it is number " + (char)('a' + i % 26) + (char)('a' + i / 26))).ToArray();
        var pdf = Scan(lines, [], y => y - (780 - y) / 55); // nearer to the next line at the end
        Assert.Equal(1, pdf.ScannedPages);
        pdf.Write(Target, pdf.Segments.Select(_ => "Nada").ToList());
        Assert.InRange(Darkest(80, 305, 300, 795), 205, 235);
    }

    [Fact]
    public void AnUnderliningGoesWithItsTextAndARuleOfThePageStays()
    {
        var pdf = Scan([(40, 700, "The title of a book here"), (40, 600, "Head of the page")], [(40, 697.5, 108, 0.8), (30, 595, 500, 0.8)]);
        pdf.Write(Target, new[] { "Uno", "Dos" });
        Assert.InRange(Darkest(70, 690, 200, 712), 205, 235);
        Assert.InRange(Darkest(90, 593, 400, 597), 0, 120);
    }

    [Fact]
    public void SpanishWordsAreCutBetweenSyllables()
    {
        string Cut(string word) { var cuts = SpanishHyphens.Cuts(word).ToList(); return string.Concat(word.Select((c, i) => cuts.Contains(i) ? "-" + c : c.ToString())); }
        Assert.Equal("cons-truc-ción", Cut("construcción"));
        Assert.DoesNotContain("l-l", Cut("caballero"));
        Assert.DoesNotContain("r-r", Cut("ferrocarril"));
    }

    // ---- With a model ----

    sealed class Model : ILlmClient, IBoundedLlmClient
    {
        public bool LosesMarks;
        public int Asked;
        public string DisplayName => "Falso";
        public int MaxInputChars => 24_000;
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct) => CompleteBoundedAsync(system, prompt, model, temperature, 0, ct);
        public Task<string> CompleteBoundedAsync(string system, string prompt, string model, double temperature, int maxOutputTokens, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(string.Join("\n", FeedTranslationPrompt.ParseNumbered(prompt).Select(s => "[" + (s.Key + 1) + "] " + Spanish(LosesMarks ? System.Text.RegularExpressions.Regex.Replace(s.Value, @"⟦\d+⟧", "") : s.Value))));
        }
        static string Spanish(string text) => text.Replace("It was the last day of the year and all of them were at the", "Era el último día del año y todos ellos estaban en el").Replace("great harbour", "gran puerto").Replace("with the men of the ship.", "« con los hombres del barco » .");
    }

    const string Sentence = "BT /F1 10 Tf 40 700 Td (It was the last day of the year and all of them were at the ) Tj /F2 10 Tf (great harbour ) Tj /F1 10 Tf (with the men of the ship.) Tj ET";

    Task<PdfTranslationOutcome> Translate(ILlmClient model) => PdfTranslator.TranslateAsync(model, "m", null, 0.3, Source, Target, CancellationToken.None, resumeFolder: Path.Combine(_dir, "resume"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItIsTranslatedEvenIfTheModelLosesTheMarks(bool loses)
    {
        Open(Sentence + " BT /F1 10 Tf 40 600 Td (It was the last day of the year and all of them were at the great harbour) Tj ET");
        var outcome = await Translate(new Model { LosesMarks = loses });
        Assert.True(outcome.Done, outcome.Status);
        Assert.DoesNotContain("sin traducir", outcome.Status);
        Assert.Equal("Era el último día del año y todos ellos estaban en el gran puerto «con los hombres del barco». Era el último día del año y todos ellos estaban en el gran puerto", Result());
        Assert.False(File.Exists(Target + ".tmp"));
    }

    [Fact]
    public async Task AScanOrADamagedFileIsLeftForTheOtherWayWithoutAskingTheModel()
    {
        var model = new Model();
        Open("BT /F1 10 Tf 3 Tr 40 700 Td (What the recognition wrote under the picture) Tj ET");
        Assert.True((await Translate(model)).NotRewritable);
        File.WriteAllText(Source, "esto no es un PDF");
        Assert.True((await Translate(model)).NotRewritable);
        Assert.Equal(0, model.Asked);
        Assert.False(File.Exists(Target));
    }
}
