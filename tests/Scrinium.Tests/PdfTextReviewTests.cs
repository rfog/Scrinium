using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Xunit;

/// <summary>Finding the PDFs with no text or a badly recognised one, and comparing it with our OCR.</summary>
public sealed class PdfTextReviewTests : IDisposable
{
    const string Good = "En un lugar de la Mancha, de cuyo nombre no quiero acordarme, no ha mucho tiempo que vivía un hidalgo de los de lanza en astillero, adarga antigua, rocín flaco y galgo corredor. ";
    const string Bad = "En un lu;ar de la Man(ha, de cu~o n0mbre no qu1ero ac0rdarme, n0 ha m%cho t1empo que v!via un h1dalgo de l0s de lan#a en a5tillero, adar$a ant1gua, r0cin fla(o y ga1go c0rredor. ";

    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-pdftext-" + Guid.NewGuid().ToString("N"));
    readonly string _base;

    public PdfTextReviewTests() => _base = Directory.CreateDirectory(Path.Combine(_dir, "base")).FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static string Times(string text, int n) => string.Concat(Enumerable.Repeat(text, n));

    static PdfTextKind? Judge(string text) => PdfTextReview.Judge(text.Length, TextScore.Of(text));

    [Fact]
    public void AGoodTextIsNotListedAndABadOneIs()
    {
        Assert.Null(Judge(Times(Good, 60)));
        Assert.Equal(PdfTextKind.Doubtful, Judge(Times(Bad, 60)));
        Assert.Equal(PdfTextKind.NoText, Judge("Página 1"));
        Assert.Equal(PdfTextKind.NoText, Judge(new string(' ', 500)));
        Assert.Null(Judge(Times("Как хорошо, что эта книга написана по-русски, а не на другом языке мира. ", 60)));
    }

    [Fact]
    public void ABadChapterInAGoodBookIsFound() => Assert.Equal(PdfTextKind.Doubtful, Judge(Times(Good, 70) + Times(Bad, 30)));

    [Fact]
    public void LettersDrawnSeveralTimesAreNotABadOcr()
    {
        var twice = string.Concat(Times(Good, 10).Select(c => char.IsLetter(c) ? c + "" + c : c.ToString()));
        Assert.Equal(PdfTextKind.Repeated, Judge(twice));
    }

    [Fact]
    public void LettersThatStandForOthersAreDoubtful()
    {
        var shifted = new string(Times(Good, 60).Select(c => c >= 'a' && c <= 'z' ? (char)('a' + (c - 'a' + 3) % 26) : c).ToArray());
        Assert.Equal(PdfTextKind.Doubtful, Judge(shifted));
    }

    [Theory]
    [InlineData("perro,", true)]
    [InlineData("«¡No!...¿Qué?»", true)]
    [InlineData("1.234,50", true)]
    [InlineData("1960s", true)]
    [InlineData("https://example.com/a?b=1", true)]
    [InlineData("l'été", true)]
    [InlineData("ci;udad", false)]
    [InlineData("n0mbre", false)]
    [InlineData("fla(o", false)]
    [InlineData("---", false)]
    public void AWordIsWellFormedOrNot(string word, bool expected) => Assert.Equal(expected, TextScore.IsWellFormed(word));

    // ---- The pages ----

    static PdfPageTexts Page(string current, string ours, bool scanned = true) => new PdfPageTexts { Scanned = scanned, Current = current, Ours = ours };

    [Fact]
    public void EachPageSaysWhichTextIsBetter()
    {
        string good = Times(Good, 4), bad = Times(Bad, 4);
        Assert.Equal(PdfTextVerdict.OursBetter, Page(bad, good).Verdict);
        Assert.Equal(PdfTextVerdict.OursBetter, Page("", good).Verdict);
        Assert.Equal(PdfTextVerdict.CurrentBetter, Page(good, bad).Verdict);
        Assert.Equal(PdfTextVerdict.CurrentBetter, Page(good, "").Verdict);
        Assert.Equal(PdfTextVerdict.CurrentBetter, Page(good, Good).Verdict); // clean, but three quarters of the page are missing
        Assert.Equal(PdfTextVerdict.Similar, Page(good, good).Verdict);
        Assert.Equal(PdfTextVerdict.NotScanned, Page(good, good, scanned: false).Verdict);
        Assert.Equal(PdfTextVerdict.OursBetter, Page(string.Concat(good.Select(c => c == ' ' ? ' ' : (char)(c - 29))), good, scanned: false).Verdict); // its letters carry others
        Assert.Null(Page("", "Lámina 3").Verdict);
    }

    [Fact]
    public void ADocumentIsCalledBetterWithOursOnlyWhenNoPageGetsWorse()
    {
        string good = Times(Good, 4), bad = Times(Bad, 4);
        PdfPageTexts win = Page(bad, good), lose = Page(good, bad), same = Page(good, good), photo = Page("", ""), digital = Page(good, good, scanned: false);
        Assert.Equal(PdfTextVerdict.OursBetter, PdfTextComparison.Of(new[] { win, win, same, photo }));
        Assert.Equal(PdfTextVerdict.Similar, PdfTextComparison.Of(new[] { win, win, win, lose }));
        Assert.Equal(PdfTextVerdict.CurrentBetter, PdfTextComparison.Of(new[] { win, lose, lose }));
        Assert.Equal(PdfTextVerdict.NotScanned, PdfTextComparison.Of(new[] { digital, digital, win }));
        Assert.Equal(PdfTextVerdict.NothingToRead, PdfTextComparison.Of(new[] { photo }));
    }

    [Fact]
    public void ThePagesToCheckAreSpreadAndLeaveTheCoversOut()
    {
        Assert.Equal(new[] { 1, 2, 3 }, PdfTextComparison.PickPages(3, 5));
        Assert.Equal(new[] { 11, 31, 51, 71, 91 }, PdfTextComparison.PickPages(100, 5));
        Assert.Empty(PdfTextComparison.PickPages(0, 5));
    }

    // ---- Letters drawn several times ----

    static string Read(string content) => new PdfTextExtractor().Extract(new MemoryStream(LaminaTextTests.Pdf(content)), "a.pdf").Trim();
    static string At(double x, double y, string text) => FormattableString.Invariant($"BT /F1 12 Tf {x} {y} Td ({text}) Tj ET ");

    [Fact]
    public void ATextDrawnTwiceToLookBoldIsReadOnce()
    {
        Assert.Equal("la luna llena", Read(At(100, 700, "la luna llena") + At(100.3, 700, "la luna llena") + At(100.6, 700, "la luna llena")));
        Assert.Equal("calle 1100", Read(At(100, 700, "calle 1100"))); // real double letters and figures stay
        Assert.Equal("eco eco", Read(At(100, 700, "eco") + At(100, 680, "eco")));
    }

    [Fact]
    public void AnotherTextUnderneathKeepsItsLetters()
    {
        // «casa» and «cosa» share three letters in the same places: none may go
        var text = Read(At(100, 700, "casa") + At(100, 700, "cosa"));
        Assert.Equal("aaaccoss", string.Concat(text.Where(char.IsLetter).OrderBy(c => c)));
    }

    // ---- The list, from an index ----

    [Fact]
    public async Task OnlyTheChosenFilesAreReadAgain()
    {
        var definition = new IndexDefinition { Name = "Docs", BaseRoot = _base, PortableId = "{Nube}/Docs" };
        var extractors = new ExtractorRegistry(new ITextExtractor[] { new PlainPdf() });
        var catalog = new IndexCatalog(() => new[] { definition }, () => Path.Combine(_dir, "indexes"), new FolderIndexer(extractors), extractors, () => _dir);
        string a = Path.Combine(_base, "a.pdf"), b = Path.Combine(_base, "b.pdf");
        foreach (var file in new[] { a, b }) File.WriteAllText(file, "viejo");
        await catalog.UpdateAsync(definition, false, null, CancellationToken.None);

        // The same size and date with another text stands for a better reading of the same file
        foreach (var file in new[] { a, b }) { var date = File.GetLastWriteTimeUtc(file); File.WriteAllText(file, "nuevo"); File.SetLastWriteTimeUtc(file, date); }
        var result = await catalog.RereadAsync(definition, new[] { "a.pdf", "no-esta.pdf" }, null, CancellationToken.None);

        Assert.Equal(1, result.Updated);
        Assert.Single(result.Failures);
        Assert.Equal("nuevo", catalog.TryGetIndexedContent(a).Trim());
        Assert.Equal("viejo", IndexContentReader.TryGetStoredContent(catalog.DirectoryFor(definition), _base, b).Trim());
        Assert.Equal(2, IndexInventory.ReadPaths(catalog.DirectoryFor(definition)).Count);
    }

    /// <summary>A "PDF" whose text is the file itself.</summary>
    sealed class PlainPdf : ITextExtractor
    {
        public IReadOnlyCollection<string> Extensions { get; } = new[] { ".pdf" };
        public string Extract(Stream stream, string fileName) => new StreamReader(stream).ReadToEnd();
    }

    [Fact]
    public async Task TheListComesFromTheIndexAndRemembersWhatWasAccepted()
    {
        File.WriteAllText(Path.Combine(_base, "bueno.pdf"), Times(Good, 60));
        File.WriteAllText(Path.Combine(_base, "malo.pdf"), Times(Bad, 60));
        File.WriteAllText(Path.Combine(_base, "vacio.pdf"), "12");
        File.WriteAllText(Path.Combine(_base, "nuestro.pdf"), Times(Good, 40));
        File.WriteAllText(Path.Combine(_base, "malo.txt"), Times(Bad, 60));
        var definition = new IndexDefinition { Name = "Docs", BaseRoot = _base, PortableId = "{Nube}/Docs" };
        var extractors = new ExtractorRegistry(new ITextExtractor[] { new PlainPdf(), new PlainTextExtractor() });
        var catalog = new IndexCatalog(() => new[] { definition }, () => Path.Combine(_dir, "indexes"), new FolderIndexer(extractors), extractors, () => _dir);
        await catalog.UpdateAsync(definition, false, null, CancellationToken.None);

        var sources = new[] { new NearDuplicateSource { Name = "Docs", BaseRoot = _base, IndexDirectory = catalog.DirectoryFor(definition) } };
        var cache = Path.Combine(_dir, "cache.bin");
        PdfTextReviewResult Find() => PdfTextReview.Find(sources, cache, (path, size, ticks, hash, length) => path.EndsWith("nuestro.pdf"), null, CancellationToken.None);
        static Dictionary<string, PdfTextKind> Kinds(PdfTextReviewResult result) => result.Suspects.ToDictionary(s => s.RelativePath, s => s.Kind);

        var expected = new Dictionary<string, PdfTextKind> { ["vacio.pdf"] = PdfTextKind.NoText, ["malo.pdf"] = PdfTextKind.Doubtful, ["nuestro.pdf"] = PdfTextKind.OnlyInIndex };
        try
        {
            var first = Find();
            Assert.Equal(4, first.Pdfs);
            Assert.Equal(expected, Kinds(first));
            Assert.True(File.Exists(cache));

            var again = Find(); // from the cache
            Assert.Equal(expected, Kinds(again));
            var bad = again.Suspects.Single(s => s.RelativePath == "malo.pdf");
            Assert.Equal(Path.Combine(_base, "malo.pdf"), bad.FullPath);

            var accepted = PdfTextAccepted.Load(_base);
            accepted.Set(bad, true);
            accepted.Save();
            Assert.True(Find().Suspects.Single(s => s.RelativePath == "malo.pdf").Accepted);
            Assert.False(PdfTextAccepted.Load(_base).Contains("malo.pdf", bad.Size + 1, bad.ModifiedTicks)); // it changed afterwards

            accepted.Set(bad, false);
            accepted.Save();
            Assert.False(Find().Suspects.Single(s => s.RelativePath == "malo.pdf").Accepted);
        }
        finally { IntegrityStore.Delete(_base); } // it lives in the data folder, not beside the base
        Assert.False(File.Exists(PdfTextAccepted.FileFor(_base)));
    }
}
