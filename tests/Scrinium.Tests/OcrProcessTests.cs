using System.Text;
using PdfSharp.Pdf.IO;
using Scrinium.Core;
using Scrinium.Ocr;
using Scrinium.Search.Extraction;
using Scrinium.Search.Scan;
using Xunit;

/// <summary>«OCR a PDF» step by step, with settings for each page. The drawing and the reading, which are of each system, are made up here.</summary>
public sealed class OcrProcessTests : IDisposable
{
    readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "scrinium-process-" + Guid.NewGuid().ToString("N"))).FullName;

    public OcrProcessTests() => TestFontResolver.Use();

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    string In(string name) => Path.Combine(_folder, name);

    /// <summary>A PDF of scanned pages; with <paramref name="bookmark"/>, one that leads to the last page.</summary>
    string Scan(int pages, bool bookmark = false, int padding = 400_000, bool inForm = false, int width = 595, int height = 842, string over = "", string pageExtra = "")
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R " + (bookmark ? "/Outlines 3 0 R" : "") + " >>",
            "<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => 5 + i * 3 + " 0 R")) + "] /Count " + pages + " >>",
            bookmark ? "<< /Type /Outlines /First 4 0 R /Last 4 0 R /Count 1 >>" : "<< >>",
            bookmark ? "<< /Title (Final) /Parent 3 0 R /Dest [" + (5 + (pages - 1) * 3) + " 0 R /Fit] >>" : "<< >>",
        };
        var content = $"q {width} 0 0 {height} 0 0 cm /Im0 Do Q" + over;
        for (var i = 0; i < pages; i++)
        {
            var at = 5 + i * 3;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Contents {at + 1} 0 R /Resources << /XObject << {(inForm ? "/Fg " + (5 + pages * 3 + i) : "/Im0 " + (at + 2))} 0 R >> /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> {pageExtra} >>");
            var drawn = inForm ? "/Fg Do" : content;
            objects.Add($"<< /Length {drawn.Length} >>\nstream\n{drawn}\nendstream");
            objects.Add($"<< /Type /XObject /Subtype /Image /Width 1240 /Height 1754 /ColorSpace /DeviceGray /BitsPerComponent 8 /Length {padding} >>\nstream\n{Noise(padding, i)}\nendstream");
        }
        for (var i = 0; inForm && i < pages; i++)
            objects.Add($"<< /Type /XObject /Subtype /Form /BBox [0 0 {width} {height}] /Resources << /XObject << /Im0 {7 + i * 3} 0 R >> >> /Length {content.Length} >>\nstream\n{content}\nendstream");
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++) { offsets.Add(pdf.Length); pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append(offset.ToString("D10")).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        var path = In("scan-" + pages + bookmark + ".pdf");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf.ToString()));
        return path;
    }

    sealed class FakeSpelling(params string[] known) : ISpelling
    {
        public IReadOnlyCollection<string> Unknown(string language, IReadOnlyCollection<string> words) => language != "es" ? null : words.Where(w => !known.Contains(w) && !known.Contains(char.ToLowerInvariant(w[0]) + w[1..])).ToList();
        public IReadOnlyList<string> Suggest(string language, string word) => known.Where(k => k[0] == word[0]).ToList();
    }

    [Fact]
    public async Task TheDocumentIsExportedAsAnEpub()
    {
        var path = Scan(3);
        var before = File.ReadAllBytes(path);
        var engine = new FakeEngine { AtOnce = 2, Written = page => new[] { "Texto de la página " + (page + 1) + "." } };
        engine.Unreadable.Add(1);
        var target = In("libro.epub");
        using (var process = await OcrProcess.OpenAsync(engine, new[] { path }, new OcrSettings { Active = new() { "es" } }, CancellationToken.None))
        {
            foreach (var page in process.Project.Pages) page.ChosenType = PageType.Text;
            var stopped = new CancellationTokenSource(); stopped.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => process.WriteEpubAsync(target, "Título", "", null, stopped.Token));
            Assert.False(File.Exists(target));
            var made = await process.WriteEpubAsync(target, "Título", "", null, CancellationToken.None);
            Assert.Equal((2, 1), (made.Pages, made.Unreadable));
        }
        Assert.Equal(before, File.ReadAllBytes(path));
        using var zip = System.IO.Compression.ZipFile.OpenRead(target);
        Assert.NotNull(zip.GetEntry("OEBPS/images/cover.jpg"));
        Assert.Equal("mimetype", zip.Entries[0].FullName);
        using var reader = new StreamReader(zip.GetEntry("OEBPS/part001.xhtml").Open());
        Assert.Contains("página 3.</p>", reader.ReadToEnd());
    }

    [Fact]
    public async Task DoubtfulWordsAreFoundPutRightAndKept()
    {
        var path = Scan(2);
        var engine = new FakeEngine
        {
            Spelling = new FakeSpelling("a", "el", "la", "no", "estómago", "capitán", "miraba", "barco", "que", "se", "hundía", "castillo"),
            Written = page => page == 0 ? new[] { "iNo! eI capitán miraba eI bar-", "co que se hun", "día estÓmago Nemo Nemo", "Nemo bqrco bar-" } : new[] { "co bqrco que", "castíllo Zxq" },
        };
        var kept = In("palabras.trabajo");
        using (var process = await OcrProcess.OpenAsync(engine, new[] { path }, new OcrSettings { Active = new() { "es" } }, CancellationToken.None, checkWords: true))
        {
            await process.PrepareAsync(new[] { 0, 1 }, CancellationToken.None);
            await process.FindDoubtsAsync(CancellationToken.None);
            var pages = process.Project.Pages;
            // Put right by itself, and the cut words are whole
            Assert.Equal("¡No! el capitán miraba el bar-\nco que se hun\ndía estómago Nemo Nemo\nNemo bqrco bar-", pages[0].Reading.Text);
            Assert.Equal(new[] { "bqrco" }, pages[0].Doubts.Select(d => d.Text)); // Nemo is there three times, and the last one goes on in the next page
            Assert.Equal(new[] { "bqrco", "castíllo", "Zxq" }, pages[1].Doubts.Select(d => d.Text));
            Assert.Equal(1, await process.OthersAsync("bqrco", CancellationToken.None));

            Assert.Equal(new[] { 0, 1 }, await process.CorrectAsync(0, pages[0].Doubts[0], "barco", everywhere: true));
            Assert.EndsWith("Nemo barco bar-", pages[0].Reading.Text);
            Assert.StartsWith("co barco que", pages[1].Reading.Text);
            await process.AcceptAsync("Zxq");
            Assert.Equal(new[] { "castíllo" }, pages[1].Doubts.Select(d => d.Text));

            // One that is cut stays cut where it was
            var cut = (await process.WordsAsync(0, CancellationToken.None)).Single(t => t.Text == "barco" && t.Rest >= 0);
            await process.CorrectAsync(0, cut, "charco", everywhere: false);
            Assert.Contains("el char-\nco que", pages[0].Reading.Text);

            // What was put right is not read again for detecting other languages
            process.Languages = new[] { "es", "en" };
            Assert.False(process.NeedsReading(0));
            await process.SaveWorkAsync(kept, 0, CancellationToken.None);
        }
        using var again = await OcrProcess.OpenAsync(engine, new[] { path }, new OcrSettings { Active = new() { "es" } }, CancellationToken.None, checkWords: true);
        Assert.True(await again.RestoreAsync(SavedWork.Load(kept), CancellationToken.None));
        await again.FindDoubtsAsync(CancellationToken.None);
        Assert.Contains("el char-\nco que", again.Project.Pages[0].Reading.Text);
        Assert.Equal(new[] { "castíllo" }, again.Project.Pages[1].Doubts.Select(d => d.Text));
    }

    [Fact]
    public async Task ScriniumDoesNotTouchWhatIsRead()
    {
        var engine = new FakeEngine { Spelling = new FakeSpelling("no", "el"), Written = _ => new[] { "iNo! eI" } };
        using var process = await Open(engine, Scan(1));
        await process.PrepareAsync(new[] { 0 }, CancellationToken.None);
        await process.FindDoubtsAsync(CancellationToken.None);
        Assert.Null(process.Project.Pages[0].Doubts);
        Assert.Equal("iNo!", process.Project.Pages[0].Reading.Words[0].Text);
    }

    /// <summary>What nothing can compress, so the original pages weigh.</summary>
    static string Noise(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return Encoding.Latin1.GetString(bytes);
    }

    static List<string> TextOf(string pdf)
    {
        int count;
        using (var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import)) count = document.PageCount;
        var texts = new string[count];
        PdfPageText.Read(pdf, Enumerable.Range(1, count).ToList(), (i, text, _) => texts[i] = text.Trim(), CancellationToken.None);
        return texts.ToList();
    }

    static bool IsLayers(string pdf, int page)
    {
        using var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
        return document.Pages[page].Resources.Elements.GetDictionary("/XObject").Elements.ContainsKey("/Bg");
    }

    static Task<OcrProcess> Open(FakeEngine engine, params string[] files) => OcrProcess.OpenAsync(engine, files, new OcrSettings(), CancellationToken.None);

    [Fact]
    public async Task EachPageIsWrittenWithItsOwnSettings()
    {
        var engine = new FakeEngine();
        using var process = await Open(engine, Scan(4));
        process.Project.Change(new[] { 0 }, own => own.Layers = false);
        process.Project.Change(new[] { 1 }, own => own.Skip = true);
        process.Project.Change(new[] { 2 }, own => { own.Layers = true; own.Turns = 1; });
        process.Project.Change(new[] { 3 }, own => own.Recognise = false);
        var target = In("nuevo.pdf");
        var written = await process.WriteAsync(target, null, CancellationToken.None);

        Assert.Equal((3, 2, 1), (written.Pages, written.Layers, written.Turned));
        Assert.Null(written.NotCompressed);
        Assert.Equal(new[] { "pagina0 giro0", "pagina2 giro1", "" }, TextOf(target));
        Assert.Equal(new[] { false, true, true }, new[] { 0, 1, 2 }.Select(i => IsLayers(target, i)));
        using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
        Assert.True(document.Pages[1].MediaBox.Width > document.Pages[1].MediaBox.Height); // rebuilt already turned
    }

    /// <summary>All the pages as layers go through our own writer, that would lose the bookmarks: page by page they stay, and lead to the page.</summary>
    [Fact]
    public async Task LayersPageByPageKeepTheBookmarksAndTheirPlaces()
    {
        using var process = await Open(new FakeEngine(), Scan(3, bookmark: true));
        process.Project.Change(new[] { 0 }, own => own.Skip = true);
        var target = In("nuevo.pdf");
        var written = await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal((2, 2), (written.Pages, written.Layers));

        using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
        var bookmark = document.Internals.Catalog.Elements.GetDictionary("/Outlines").Elements.GetDictionary("/First");
        var goesTo = ((PdfSharp.Pdf.Advanced.PdfReference)bookmark.Elements.GetArray("/Dest").Elements[0]).ObjectID;
        Assert.Equal(document.Pages[1].Reference.ObjectID, goesTo);
        Assert.True(IsLayers(target, 1));
    }

    [Fact]
    public async Task AllAtOnceADocumentWithBookmarksKeepsItsPages()
    {
        using var process = await OcrProcess.OpenAsync(new FakeEngine(), new[] { Scan(2, bookmark: true) }, new OcrSettings(), CancellationToken.None, wholeDocument: true);
        var written = await process.WriteAsync(In("nuevo.pdf"), null, CancellationToken.None);
        Assert.Equal(0, written.Layers);
        Assert.Equal("tiene marcadores", written.NotCompressed);
    }

    [Fact]
    public async Task LayersThatDoNotSaveAreOnlyUsedWhenAskedFor()
    {
        var source = Scan(1, padding: 10);
        using var process = await Open(new FakeEngine { Noisy = true }, source);
        Assert.Equal("comprimir no ahorraba", (await process.WriteAsync(In("a.pdf"), null, CancellationToken.None)).NotCompressed);
        process.Project.Document.Layers = true;
        Assert.Equal(1, (await process.WriteAsync(In("b.pdf"), null, CancellationToken.None)).Layers);
    }

    [Fact]
    public async Task AllAtOnceAPageThatCannotBeReadStaysAsItIs()
    {
        var source = Scan(3);
        using var process = await OcrProcess.OpenAsync(new FakeEngine { Unreadable = { 1 } }, new[] { source }, new OcrSettings(), CancellationToken.None, wholeDocument: true);
        var target = In("nuevo.pdf");
        var written = await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal(3, written.Pages);
        Assert.StartsWith("la página 2 no se pudo leer", written.NotCompressed);
        Assert.Equal(new[] { true, false, true }, TextOf(target).Select(text => text.Contains("pagina")));

        using var none = await OcrProcess.OpenAsync(new FakeEngine { Unreadable = { 0, 1, 2 } }, new[] { source }, new OcrSettings(), CancellationToken.None, wholeDocument: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => none.WriteAsync(In("ninguno.pdf"), null, CancellationToken.None));
        Assert.False(File.Exists(In("ninguno.pdf")));
    }

    [Fact]
    public async Task TheOnlyImageSaysWhyItCannotBeUsed()
    {
        using var process = await OcrProcess.OpenAsync(new FakeEngine(), new[] { In("roto.jpg") }, new OcrSettings(), CancellationToken.None, wholeDocument: true);
        Assert.Equal("no es una imagen", (await Assert.ThrowsAsync<InvalidOperationException>(() => process.WriteAsync(In("nuevo.pdf"), null, CancellationToken.None))).Message);
    }

    /// <summary>A PDF made by a program got its text twice: every word was found and copied two times.</summary>
    [Fact]
    public async Task APageKeepsTheTextItShowsAndNoOtherIsAdded()
    {
        using var process = await Open(new FakeEngine(), Scan(1, over: " BT /F1 12 Tf 40 700 Td (texto propio de la hoja) Tj ET"));
        var target = In("nuevo.pdf");
        await process.WriteAsync(target, null, CancellationToken.None);
        Assert.True(process.Project.Pages[0].HasItsText);
        Assert.Equal(new[] { "texto propio de la hoja" }, TextOf(target));

        using var whole = await OcrProcess.OpenAsync(new FakeEngine(), new[] { process.Project.Pages[0].File }, new OcrSettings(), CancellationToken.None, wholeDocument: true);
        await whole.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal(new[] { "texto propio de la hoja" }, TextOf(target));
    }

    [Fact]
    public async Task AStampOnAScanDoesNotKeepItFromBeingRead()
    {
        using var process = await Open(new FakeEngine(), Scan(1, over: " BT /F1 12 Tf 40 20 Td (n1) Tj ET"));
        var target = In("nuevo.pdf");
        await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Contains("n1", TextOf(target)[0]);
        Assert.Contains("pagina0", TextOf(target)[0]);
    }

    const string OldText = " 1 w 5 5 m 5 800 l S BT 3 Tr /F1 12 Tf 40 700 Td (texto de antes) Tj 0 -20 Td (otra linea) Tj ET";

    /// <summary>A thesis that Acrobat had read better than Windows.</summary>
    [Fact]
    public async Task TheTextOfAnEarlierOcrIsKeptInThePagesThatAreCompressed()
    {
        var engine = new FakeEngine();
        using var process = await Open(engine, Scan(2, over: OldText));
        await process.PrepareAsync(new[] { 0, 1 }, CancellationToken.None);
        process.Project.Document.KeepText = true;
        process.Project.Change(new[] { 1 }, own => own.KeepText = false);
        Assert.True(process.NeedsReading(0));
        Assert.False(process.NeedsReading(1));
        var reads = engine.Reads;
        await process.PrepareAsync(new[] { 0, 1 }, CancellationToken.None);
        Assert.Equal(reads, engine.Reads); // it was already known how the page is
        var reading = process.Project.Pages[0].Reading;
        Assert.Equal("texto de antes\notra linea", reading.Text);
        Assert.InRange(reading.Words[0].X, reading.PixelWidth * 38 / 595.0, reading.PixelWidth * 42 / 595.0);

        var target = In("nuevo.pdf");
        var written = await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal(2, written.Layers);
        Assert.Equal("texto de antes otra linea", string.Join(" ", TextOf(target)[0].Split((char[])null, StringSplitOptions.RemoveEmptyEntries)));
        Assert.Equal("pagina1 giro0", TextOf(target)[1]);

        process.Project.Document.KeepText = null;
        Assert.True(process.NeedsReading(0));
        process.Project.Pages[0].Reading.Corrected = 1; // by hand: only a choice for that page loses it
        Assert.False(process.NeedsReading(0));
        process.Project.Change(new[] { 0 }, own => own.KeepText = false);
        Assert.True(process.NeedsReading(0));
    }

    [Fact]
    public async Task APageWithoutAnEarlierTextIsReadAlthoughThatIsWanted()
    {
        var engine = new FakeEngine();
        using var process = await Open(engine, Scan(1));
        process.Project.Document.KeepText = true;
        await process.PrepareAsync(0, CancellationToken.None);
        Assert.False(process.NeedsReading(0));
        Assert.Equal("pagina0 giro0", process.Project.Pages[0].Reading.Text);
        process.Project.Document.KeepText = null;
        Assert.False(process.NeedsReading(0)); // it is the same
        Assert.Equal(1, engine.Reads);
    }

    [Theory]
    [InlineData("", 0, 0.1, 0.1)]
    [InlineData("/Rotate 90", 0, 0.9, 0.1)]
    [InlineData("/Rotate 90", 3, 0.1, 0.1)]
    [InlineData("/Rotate 180", 2, 0.1, 0.1)]
    [InlineData("/CropBox [100 200 500 800]", 0, null, null)] // the letters are outside
    public void TheEarlierTextIsFoundWhereItIsSeen(string pageExtra, int turns, double? x, double? y)
    {
        var words = Scrinium.Search.Extraction.PdfPageWords.Read(Scan(1, over: " BT 3 Tr /F1 10 Tf 59.5 754 Td (uno dos) Tj ET", pageExtra: pageExtra), 0, turns, 1000, true, out var lines);
        if (x == null) { Assert.Empty(words); return; }
        Assert.Equal(new[] { "uno", "dos" }, words.Select(w => w.Text));
        Assert.Equal(new[] { 0 }, lines);
        var wide = pageExtra.Contains("90") != (turns % 2 != 0);
        Assert.InRange(words[0].X / 1000, x.Value - 0.02, x.Value + 0.02);
        Assert.InRange(words[0].Y / (wide ? 1000 * 595 / 842.0 : 1000 * 842 / 595.0), y.Value - 0.02, y.Value + 0.02);
    }

    /// <summary>Some marks of Acrobat, and too many to be a scan: the old text goes all the same.</summary>
    [Fact]
    public async Task TheEarlierTextIsNotLeftBesideTheNewOne()
    {
        using var process = await Open(new FakeEngine(), Scan(1, over: string.Concat(Enumerable.Repeat(" 0 0 m 9 9 l S", 60)) + OldText));
        Assert.NotNull(process.Project.Pages[0].WhyNotLayers);
        var target = In("nuevo.pdf");
        await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal(new[] { "pagina0 giro0" }, TextOf(target));
    }

    /// <summary>A scanned letter with links kept the text of its earlier OCR beside the new one.</summary>
    [Fact]
    public async Task TheHiddenTextOfAScanWithLinksGivesWayToTheNewOne()
    {
        using var process = await Open(new FakeEngine(), Scan(1, over: " BT 3 Tr /F1 12 Tf 40 700 Td (oculto) Tj ET", pageExtra: "/Annots [<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] >>]"));
        var target = In("nuevo.pdf");
        await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal(new[] { "pagina0 giro0" }, TextOf(target));
        Assert.Null(process.Project.Pages[0].Problem);
    }

    [Fact]
    public async Task OtherLanguagesToDetectForgetOnlyWhatWasDetected()
    {
        var engine = new FakeEngine();
        using var process = await Open(engine, Scan(2));
        process.Project.Change(new[] { 1 }, own => own.Language = "en");
        await process.ReadAsync(null, null, CancellationToken.None);
        process.Languages = process.Languages.Reverse().ToList(); // the same ones
        Assert.False(process.NeedsReading(0));
        process.Languages = new[] { "en" };
        Assert.True(process.NeedsReading(0));
        Assert.False(process.NeedsReading(1));
        await process.CloseAsync();
    }

    [Fact]
    public async Task APageIsReadAgainOnlyWhenItsReadingIsNoLongerGood()
    {
        var engine = new FakeEngine();
        using var process = await Open(engine, Scan(3));
        await process.ReadAsync(null, null, CancellationToken.None);
        Assert.Equal(3, engine.Reads);

        process.Project.Document.Thickness = 2; // how it is written, not what it says
        await process.ReadAsync(null, null, CancellationToken.None);
        Assert.Equal(3, engine.Reads);

        process.Project.Change(new[] { 1 }, own => own.Language = "en");
        process.Project.Change(new[] { 2 }, own => own.Turns = 0); // as it was found to be
        Assert.Equal(new[] { false, true, false }, Enumerable.Range(0, 3).Select(process.NeedsReading));
        await process.WriteAsync(In("nuevo.pdf"), null, CancellationToken.None);
        Assert.Equal(4, engine.Reads);

        process.Project.Reset(new[] { 1 });
        Assert.True(process.NeedsReading(1));
    }

    [Theory]
    [InlineData(346, 490)] // a pocket book
    [InlineData(100, 142)]
    [InlineData(1684, 2383)] // A1
    public async Task APageWhosePictureCannotBeMeasuredKeepsItsSize(int width, int height)
    {
        using var process = await Open(new FakeEngine(), Scan(2, inForm: true, width: width, height: height));
        process.Project.Change(new[] { 0, 1 }, own => own.Layers = true);
        process.Project.Change(new[] { 1 }, own => own.Turns = 1);
        var target = In("tamaño.pdf");
        Assert.Equal(2, (await process.WriteAsync(target, null, CancellationToken.None)).Layers);
        using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
        Assert.Equal(width, document.Pages[0].MediaBox.Width, 1.0);
        Assert.Equal(height, document.Pages[0].MediaBox.Height, 1.0);
        Assert.Equal(height, document.Pages[1].MediaBox.Width, 1.0);
        Assert.Equal(width, document.Pages[1].MediaBox.Height, 1.0);
    }

    [Fact]
    public async Task ThePreviewIsThePageThatWillBeWritten()
    {
        var engine = new FakeEngine();
        using var process = await Open(engine, Scan(2));
        process.Project.Change(new[] { 0 }, own => own.Turns = 1);
        var layers = await process.PreviewAsync(0, 300, CancellationToken.None);
        Assert.True(layers.Layers);
        Assert.True(layers.Bytes > 0);
        Assert.InRange(layers.OriginalBytes, 400_000, 401_000); // the picture of that page, not the whole file
        Assert.InRange(layers.Saved.Value, 1, 99);
        Assert.Equal(300, layers.Picture.Width);

        var drawn = engine.Draws;
        process.Project.Change(new[] { 0 }, own => own.Thickness = 0);
        await process.PreviewAsync(0, 300, CancellationToken.None);
        Assert.Equal(drawn + 1, engine.Draws); // only the PDF made to look at it: the page was kept

        process.Project.Change(new[] { 0 }, own => own.Layers = false);
        var original = await process.PreviewAsync(0, 300, CancellationToken.None);
        Assert.False(original.Layers);
        Assert.Equal((300, 212), (original.Picture.Width, original.Picture.Height)); // A4 on its side
    }

    [Fact]
    public async Task ImagesAsLayersAndAsTheyAreKeepTheirOrder()
    {
        var files = new[] { "a.jpg", "b.jpg", "roto.jpg", "d.jpg" }.Select(In).ToArray();
        foreach (var file in files) File.WriteAllBytes(file, FakeEngine.SmallJpeg);
        using var process = await Open(new FakeEngine(), files);
        process.Project.Change(new[] { 1 }, own => { own.Layers = false; own.Turns = 3; });
        var target = In("nuevo.pdf");
        var written = await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal((3, 2, 1, 1), (written.Pages, written.Layers, written.Turned, written.Unreadable));
        Assert.NotNull(process.Project.Pages[2].Problem);
        Assert.Equal(new[] { "a giro0", "b giro3", "d giro0" }, TextOf(target));
        Assert.Equal(new[] { true, false, true }, new[] { 0, 1, 2 }.Select(i => IsLayers(target, i)));
        using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
        Assert.Equal(270, document.Pages[1].Rotate);
    }

    [Fact]
    public async Task ADamagedPdfIsSaidInWords()
    {
        File.WriteAllText(In("roto.pdf"), "%PDF-1.4 nada");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Open(new FakeEngine(), In("roto.pdf")));
        Assert.Equal("está dañado o no es un PDF", ex.Message);

        // The system does not open it, and PDFsharp does not say why
        var locked = Scan(1);
        File.WriteAllText(locked, File.ReadAllText(locked, Encoding.Latin1).Replace("/Root 1 0 R >>", "/Root 1 0 R /Encrypt << >> >>"), Encoding.Latin1);
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Open(new FakeEngine { Refuses = true }, locked));
        Assert.Contains("contraseña", ex.Message);
    }

    [Fact]
    public async Task TheSourceIsNeverTheTarget()
    {
        var source = Scan(1);
        using var process = await Open(new FakeEngine(), source);
        await Assert.ThrowsAsync<InvalidOperationException>(() => process.WriteAsync(source, null, CancellationToken.None));
    }

    [Fact]
    public async Task PreparingTellsTheTypeAndTheTurnOfEveryPageAndGoesOnFromWhereItWasLeft()
    {
        var engine = new FakeEngine { Found = { [1] = 2 }, Unreadable = { 3 } };
        using var process = await Open(engine, Scan(5));
        process.Project.Change(new[] { 2 }, own => own.Recognise = false);
        process.Project.Change(new[] { 4 }, own => own.Skip = true);
        await process.PrepareAsync(0, CancellationToken.None);
        await process.PrepareAsync(0, CancellationToken.None);
        Assert.Equal(1, engine.Reads);
        Assert.False(process.Project.IsPrepared);
        Assert.Equal(new[] { 1, 2, 3 }, Enumerable.Range(0, 5).Where(process.NeedsPreparing));

        foreach (var page in new[] { 1, 2, 3, 4 }) await process.PrepareAsync(page, CancellationToken.None);
        Assert.True(process.Project.IsPrepared);
        Assert.Equal(new[] { true, true, true, false, false }, process.Project.Pages.Select(p => p.Type != null));
        Assert.Equal(new[] { 1 }, Enumerable.Range(0, 5).Where(process.Project.TurnedByItself));
        Assert.Equal(4, engine.Reads); // the one left out is not read; the one whose text is not wanted, only to know what it is
    }

    [Fact]
    public async Task SeveralPagesArePreparedAtOnceAndWhichOneEndsFirstDoesNotMatter()
    {
        var engine = new FakeEngine { AtOnce = 3, Found = { [0] = 1, [2] = 3, [3] = 2, [4] = 1 }, Unreadable = { 5 } };
        engine.Delay = page => TimeSpan.FromMilliseconds(page % 3 == 2 ? 20 : 150); // the last one of each group ends first
        using var process = await Open(engine, Scan(8));
        await process.PrepareAsync(Enumerable.Range(0, 8).ToList(), CancellationToken.None);

        Assert.True(process.Project.IsPrepared);
        Assert.Equal(3, engine.MostAtOnce);
        Assert.Equal(8, engine.Reads);
        Assert.Equal(new[] { 5 }, Enumerable.Range(0, 8).Where(i => process.Project.Pages[i].Problem != null));
        Assert.Equal(Enumerable.Range(0, 8).Where(i => i != 5).Select(i => "pagina" + i), process.Project.Pages.Where(p => p.Reading != null).Select(p => p.Reading.Words[0].Text));
        Assert.Equal(new[] { 0, 0, 0, 3, 3, 3, 1, 1 }, Enumerable.Range(0, 8).Select(i => engine.Likely[i])); // of the last page of the group before that was read
    }

    [Fact]
    public async Task StoppingHalfwayWaitsForThePagesBeingReadAndKeepsThem()
    {
        using var stop = new CancellationTokenSource();
        var engine = new FakeEngine { AtOnce = 2, Delay = page => { if (page == 3) stop.Cancel(); return TimeSpan.FromMilliseconds(50); } };
        using var process = await Open(engine, Scan(6));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => process.PrepareAsync(Enumerable.Range(0, 6).ToList(), stop.Token));
        Assert.Equal(0, engine.Now);
        Assert.True(engine.Reads <= 4);
        Assert.DoesNotContain(new[] { 0, 1 }, process.NeedsPreparing);
        await process.PrepareAsync(Enumerable.Range(0, 6).ToList(), CancellationToken.None);
        Assert.True(process.Project.IsPrepared);
    }

    [Fact]
    public async Task ATurnFixedByHandIsNotFoundOutAgain()
    {
        var engine = new FakeEngine { Found = { [0] = 2, [1] = 1 } };
        using var process = await Open(engine, Scan(2));
        var project = process.Project;
        foreach (var page in new[] { 0, 1 }) await process.PrepareAsync(page, CancellationToken.None);
        project.FixTurn(0, 0); // it was right
        Assert.False(process.NeedsReading(0));
        project.FixTurn(1, -1);
        project.FixTurn(1, -1);
        Assert.Equal((2, 3), (project.TurnsOf(0), project.TurnsOf(1)));
        Assert.DoesNotContain(Enumerable.Range(0, 2), project.TurnedByItself);
        Assert.True(project.IsPrepared);

        process.Languages = new[] { "en" }; // everything has to be read again
        engine.Found.Clear();
        var target = In("nuevo.pdf");
        await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal(new[] { "pagina0 giro2", "pagina1 giro3" }, TextOf(target));

        project.Pages[1].Own.Turns = null;
        Assert.Equal(1, project.TurnsOf(1)); // the one that was found, at once
        Assert.True(process.NeedsReading(1));
    }

    /// <summary>Scanned lying: the right pages one way and the left ones the other, with blank pages of both sides among them.</summary>
    [Fact]
    public async Task ABlankPageIsStoodAsTheOthersOnlyWhenAsked()
    {
        var engine = new FakeEngine { Lying = true, Found = { [0] = 1, [1] = 3, [2] = 1, [3] = 3, [6] = 1 }, Blank = { 4, 5 } };
        using var process = await Open(engine, Scan(7, width: 842, height: 595));
        var project = process.Project;
        for (var page = 0; page < 7; page++) await process.PrepareAsync(page, CancellationToken.None);
        int[] Turns() => Enumerable.Range(0, 7).Select(project.TurnsOf).ToArray();
        Assert.Equal(new[] { 1, 3, 1, 3, 0, 0, 1 }, Turns());

        project.GuessTurnsOfBlanks(true);
        Assert.Equal(new[] { 1, 3, 1, 3, 1, 3, 1 }, Turns());
        Assert.True(project.TurnedByItself(5));
        Assert.False(process.NeedsReading(5));
        project.FixTurn(5, 1);
        Assert.Equal((0, null), (project.TurnsOf(5), project.GuessedTurns(5))); // what is chosen by hand is what counts
        project.Pages[5].Own.Turns = null;

        var target = In("nuevo.pdf");
        Assert.Equal(7, (await process.WriteAsync(target, null, CancellationToken.None)).Turned);
        using (var document = PdfReader.Open(target, PdfDocumentOpenMode.Import)) Assert.All(document.Pages.Cast<PdfSharp.Pdf.PdfPage>(), p => Assert.True(p.MediaBox.Height > p.MediaBox.Width));

        project.GuessTurnsOfBlanks(false);
        Assert.Equal(new[] { 1, 3, 1, 3, 0, 0, 1 }, Turns());
    }

    [Fact]
    public void TheShapeOfABlankPageOnlyCountsWhenItIsAPageOfTheSameSize()
    {
        static OcrProjectPage Page(PageType type, double width, double height, int turns = 0) => new() { FoundType = type, Width = width, Height = height, FoundTurns = turns };
        static int[] Guess(params OcrProjectPage[] pages)
        {
            var project = new OcrProject(false, pages, new());
            project.GuessTurnsOfBlanks(true);
            return Enumerable.Range(0, pages.Length).Select(project.TurnsOf).ToArray();
        }
        var text = Page(PageType.Text, 5, 8);
        Assert.Equal(new[] { 0, 0, 0 }, Guess(text, Page(PageType.Blank, 5, 8), text)); // as the others already
        Assert.Equal(new[] { 0, 0, 0 }, Guess(text, Page(PageType.Blank, 10.5, 8), text)); // the inside of the covers, open
        Assert.Equal(new[] { 0, 1, 0 }, Guess(text, Page(PageType.Blank, 8, 5), text));
        Assert.Equal(new[] { 0, 0, 0 }, Guess(text, Page(PageType.Picture, 8, 5), text)); // a drawing may lie on purpose
        Assert.Equal(new[] { 0, 0, 0 }, Guess(text, Page(PageType.Blank, 5, 8, turns: 1), text)); // stains taken for sideways letters
        Assert.Equal(new[] { 0, 0, 0 }, Guess(text, Page(PageType.Blank, 8, 5), Page(PageType.Text, 8, 5))); // no shape is the usual one
    }

    /// <summary>What was chosen for a page goes before what was chosen for its type, and that before the document.</summary>
    [Fact]
    public void ThePageGoesBeforeItsTypeAndTheTypeBeforeTheDocument()
    {
        var pages = new[] { PageType.Text, PageType.Text, PageType.Picture }.Select(t => new OcrProjectPage { FoundType = t }).Append(new OcrProjectPage()).ToArray();
        var project = new OcrProject(false, pages, new());
        int?[] Thickness() => Enumerable.Range(0, 4).Select(i => project.SettingsOf(i).Thickness).ToArray();
        project.Document.Thickness = 0;
        project.OfType(PageType.Text).Thickness = 2;
        pages[1].Own.Thickness = 1;
        Assert.Equal(new int?[] { 2, 1, 0, 0 }, Thickness()); // the last one has no type yet

        pages[2].ChosenType = PageType.Text; // corrected by hand: it takes those of its new type
        Assert.Equal(new int?[] { 2, 1, 2, 0 }, Thickness());
        pages[2].ChosenType = null;
        Assert.Equal(PageType.Picture, pages[2].Type);
        project.ResetType(PageType.Text);
        Assert.Equal(new int?[] { 0, 1, 0, 0 }, Thickness());
    }

    /// <summary>Left out by its type, and not read again nor of another type for having been read as its type says.</summary>
    [Fact]
    public async Task TheSettingsOfATypeAreWritten()
    {
        var engine = new FakeEngine { Blank = { 1 } };
        using var process = await Open(engine, Scan(3));
        for (var page = 0; page < 3; page++) await process.PrepareAsync(page, CancellationToken.None);
        Assert.Equal(PageType.Blank, process.Project.Pages[1].Type);
        var others = process.Project.Pages[0].Type.Value;
        process.Project.OfType(PageType.Blank).Skip = true;
        process.Project.OfType(others).Turns = 1;
        Assert.True(process.NeedsReading(0));
        Assert.True(process.Project.IsPrepared);

        var target = In("tipos.pdf");
        await process.WriteAsync(target, null, CancellationToken.None);
        Assert.Equal(others, process.Project.Pages[0].Type);
        Assert.False(process.NeedsReading(0));
        using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
        Assert.Equal(2, document.PageCount);
        Assert.All(document.Pages.Cast<PdfSharp.Pdf.PdfPage>(), p => Assert.True(p.MediaBox.Width > p.MediaBox.Height));
    }

    /// <summary>A page of dialogue with many words cut at the end of the line, that was turned upside down because its writing was taken for noise.</summary>
    [Fact]
    public void ManyCommonWordsAreWritingAlsoWithFewLongOnes()
    {
        const string Upright = "es la de un no se y a en el que lo su con al le ya o si me Debe tomar tam- bién 12, —No. 3.a —¿Y? casa",
            Down = "18 opn!nbz! ns op p os opnd uqtuoq p JOd apsaons onb so pnt asufi ap p oftp upa sa aseas aqoou ap auqos eponb as oqno usanoe as aqoou esa esed os JOIOP op sop p ua";
        Assert.False(ImageFolder.ReadsAsWriting(Upright.Split(' ')));
        Assert.True(ImageFolder.ReadsAsWriting(Upright.Split(' '), "español"));
        Assert.False(ImageFolder.ReadsAsWriting(Down.Split(' '), "español"));
        Assert.False(ImageFolder.ReadsAsWriting("o a y o o e a o y a o a o o y a o a o".Split(' '), "español"));
    }

    // ---- Joined pages ----

    /// <summary>A mural printed lying on two facing pages: they are one page, turned whole, and the bookmark of the second one leads to it.</summary>
    [Fact]
    public async Task TwoPagesAreWrittenAsOneAndCanBeSeparatedAgain()
    {
        var engine = new FakeEngine { Found = { [2] = 1, [3] = 1 } };
        var process = await Open(engine, Scan(4, bookmark: true));
        var project = process.Project;
        for (var i = 0; i < 4; i++) await process.PrepareAsync(i, CancellationToken.None);
        engine.Found[0] = 1; // the joined page is the first of its file
        Assert.Equal(2, await process.JoinAsync(new[] { 3, 2 }, null, CancellationToken.None));
        Assert.Equal(("3-4", 2, false), (project.NumberOf(2), project.PlaceOf(3), project.IsPrepared));
        Assert.Equal(new[] { 2 }, Enumerable.Range(0, 4).Where(process.NeedsPreparing));
        await process.PrepareAsync(2, CancellationToken.None);
        Assert.True(project.IsPrepared);
        Assert.Equal(new[] { 2 }, Enumerable.Range(0, 4).Where(project.TurnedByItself));

        var preview = await process.PreviewAsync(2, 300, CancellationToken.None);
        Assert.True(preview.Layers);
        Assert.InRange(preview.Picture.Height, 423, 425); // 842 x 1190
        Assert.InRange(preview.OriginalBytes, 800_000, 802_000);

        var target = In("unidas.pdf");
        foreach (var layers in new[] { true, false })
        {
            project.Change(new[] { 2 }, own => own.Layers = layers);
            var written = await process.WriteAsync(target, null, CancellationToken.None);
            Assert.Equal((3, 1), (written.Pages, written.Turned));
            Assert.Equal(new[] { "pagina0 giro0", "pagina1 giro0", "unida0 giro1" }, TextOf(target).Select(t => t.Replace("pagina0 giro1", "pagina0 giro0")));
            using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
            var page = document.Pages[2];
            Assert.Equal(layers ? (842, 1190, 0) : (1190, 842, 90), ((int)Math.Round(page.MediaBox.Width), (int)Math.Round(page.MediaBox.Height), page.Elements.GetInteger("/Rotate")));
            Assert.Equal(layers, IsLayers(target, 2));
            var bookmark = document.Internals.Catalog.Elements.GetDictionary("/Outlines").Elements.GetDictionary("/First");
            Assert.Equal(page.Reference.ObjectID, ((PdfSharp.Pdf.Advanced.PdfReference)bookmark.Elements.GetArray("/Dest").Elements[0]).ObjectID);
        }

        var file = project.Pages[2].File;
        Assert.True(File.Exists(file));
        await process.SeparateAsync(2, CancellationToken.None);
        Assert.False(File.Exists(file));
        Assert.True(project.IsPrepared); // what was known of each one is still known
        Assert.Equal(1, project.TurnsOf(3));
        Assert.Equal(4, (await process.WriteAsync(target, null, CancellationToken.None)).Pages);
        process.Dispose();
    }

    [Fact]
    public async Task ThePagesOfAJoinedOneKeepTheirTurnTheirPictureAndTheirLinks()
    {
        using var process = await Open(new FakeEngine(), Scan(2, pageExtra: "/Rotate 90 /Annots [<< /Type /Annot /Subtype /Link /Rect [0 0 10 20] >>]"));
        await process.JoinAsync(new[] { 0, 1 }, new JoinLayout(false, Reversed: true), CancellationToken.None);
        Assert.Equal("tiene enlaces o notas", process.Project.Pages[0].WhyNotLayers);
        var target = In("enlaces.pdf");
        Assert.Equal(1, (await process.WriteAsync(target, null, CancellationToken.None)).Pages);
        using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
        var page = document.Pages[0];
        Assert.Equal((1684, 595, 0), ((int)page.MediaBox.Width, (int)page.MediaBox.Height, page.Elements.GetInteger("/Rotate")));
        var links = page.Elements.GetArray("/Annots");
        var places = Enumerable.Range(0, links.Elements.Count).Select(i => links.Elements.GetDictionary(i).Elements.GetRectangle("/Rect")).Select(r => (r.X1, r.Y1, r.X2, r.Y2)).ToHashSet();
        Assert.Equal(new[] { (0.0, 585.0, 20.0, 595.0), (842.0, 585.0, 862.0, 595.0) }.ToHashSet(), places);
        Assert.Equal(new[] { "unida0 giro0" }, TextOf(target));
        // The first page goes at the right
        var drawn = Encoding.Latin1.GetString(PdfSharp.Pdf.Content.ContentReader.ReadContent(page).ToContent());
        Assert.Matches(@"0 -1 1 0 842 595 cm\s+/P0 Do", drawn);
        Assert.Matches(@"0 -1 1 0 0 595 cm\s+/P1 Do", drawn);
    }

    [Fact]
    public async Task ImagesAreJoinedToo()
    {
        var files = new[] { "a.jpg", "b.jpg", "c.jpg" }.Select(In).ToArray();
        foreach (var file in files) File.WriteAllBytes(file, FakeEngine.SmallJpeg);
        using var process = await Open(new FakeEngine(), files);
        await process.JoinAsync(new[] { 0, 1 }, null, CancellationToken.None);
        Assert.Equal(1240, process.Project.Pages[0].Joined.PixelWidth);
        Assert.Equal(files[0], process.Project.File);
        var written = await process.WriteAsync(In("nuevo.pdf"), null, CancellationToken.None);
        Assert.Equal((2, 2, 0), (written.Pages, written.Layers, written.Unreadable));
        await process.SeparateAsync(0, CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentException>(() => process.JoinAsync(new[] { 0, 2 }, null, CancellationToken.None));
    }

    /// <summary>A picture upright, of two pages with six columns of words each, and a shade between them.</summary>
    static ScanImage Spread(double at, bool shade)
    {
        const int W = 1400, H = 1000;
        var rgb = Enumerable.Repeat((byte)230, W * H * 3).ToArray();
        if (shade) for (var x = 0; x < W; x++) { var dark = 40 - Math.Abs(x - at * W); if (dark > 0) for (var y = 0; y < H; y++) for (var k = 0; k < 3; k++) rgb[(y * W + x) * 3 + k] = (byte)(230 - dark); }
        return new ScanImage { Rgb = rgb, Width = W, Height = H };
    }

    [Theory]
    [InlineData(0.47, true, 0.47)]  // the shade tells
    [InlineData(0.47, false, 0.5)]  // with none, the middle between both texts
    public void TheSpineIsFound(double shade, bool shaded, double expected)
    {
        // In dots of a picture half as wide: the left text ends at 0.44 and the right one begins at 0.56
        var words = Enumerable.Range(0, 200).Select(i => new ScanWord { Text = "a", X = (i % 2 == 0 ? 0.08 : 0.56) * 700, Width = 0.36 * 700, Y = i, Height = 5 }).ToList();
        Assert.InRange(PageGutter.Find(Spread(shade, shaded), words, 700), expected - 0.004, expected + 0.004);
    }

    [Fact]
    public async Task APageCutInTwoIsTwoPagesAndCanBeOneAgain()
    {
        var source = Scan(4, bookmark: true, width: 842, height: 595);
        using var process = await Open(new FakeEngine(), source);
        var project = process.Project;
        await process.JoinAsync(new[] { 2, 3 }, null, CancellationToken.None);
        project.Pages[1].Own.Thickness = 2;
        await process.SplitAsync(new Dictionary<int, double> { [0] = 0.4, [1] = 0.5 }, CancellationToken.None);

        Assert.Equal(6, project.Pages.Count);
        Assert.Equal(4, project.PlaceOf(5));                       // the joined ones moved on
        Assert.Equal("5-6", project.NumberOf(4));
        Assert.Equal(2, project.Pages[3].Own.Thickness);           // each half keeps what was chosen
        Assert.False(project.CanSplit(0));
        Assert.True(project.CanMend(1));
        project.Document.Layers = false; // the pictures made up here have always the same shape
        var target = In("partido.pdf");
        Assert.Equal(5, (await process.WriteAsync(target, null, CancellationToken.None)).Pages);
        using (var document = PdfReader.Open(target, PdfDocumentOpenMode.Import))
        {
            Assert.InRange(document.Pages[0].MediaBox.Width, 336, 338);
            Assert.InRange(document.Pages[1].MediaBox.Width, 504, 506);
            Assert.InRange(document.Pages[1].MediaBox.Height, 594, 596);
        }
        await process.MendAsync(new[] { 1 }, CancellationToken.None);
        await process.MendAsync(new[] { 1 }, CancellationToken.None);
        Assert.Equal((4, project.File), (project.Pages.Count, project.Working));
        Assert.Equal(2, project.PlaceOf(3));
        Assert.Equal(new[] { 0, 1, 2, 3 }, Enumerable.Range(0, 4).Select(i => project.Unjoined(i).Index));
    }

    /// <summary>Lying pages are cut as they are read, and their links go with their half; what led to the page leads to the first one.</summary>
    [Fact]
    public async Task ALyingPageOfAPdfIsCutAsItIsRead()
    {
        var source = Scan(1, width: 595, height: 842, pageExtra: "/Annots [<< /Type /Annot /Subtype /Link /Rect [10 700 60 720] >> << /Type /Annot /Subtype /Link /Rect [10 100 60 120] >>]");
        using var process = await Open(new FakeEngine(), source);
        process.Project.Pages[0].Own.Turns = 1; // its left side is what is below
        await process.SplitAsync(new Dictionary<int, double> { [0] = 0.25 }, CancellationToken.None);
        using var document = PdfReader.Open(process.Project.Working, PdfDocumentOpenMode.Import);
        Assert.Equal((0, 210), (document.Pages[0].MediaBox.Y1, Math.Round(document.Pages[0].MediaBox.Y2)));
        Assert.Equal((210, 842), (Math.Round(document.Pages[1].MediaBox.Y1), document.Pages[1].MediaBox.Y2));
        Assert.Equal(new[] { 100.0, 700.0 }, document.Pages.Cast<PdfSharp.Pdf.PdfPage>().Select(p => p.Elements.GetArray("/Annots").Elements.GetDictionary(0).Elements.GetRectangle("/Rect").Y1));
    }

    /// <summary>The bookmarks go to the page they were put in, whatever is cut, joined or left out after that.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheNewPdfSaysItsTitleItsAuthorAndItsChapters(bool layers)
    {
        using var process = await Open(new FakeEngine(), Scan(6, bookmark: true, width: 842, height: 595));
        var project = process.Project;
        Assert.Equal(("", "", 1), (project.Title, project.Author, project.Bookmarks));
        (project.Title, project.Author) = (" El camión ñandú ", "Núñez, José");
        project.Chapters = new() { new(project.Pages[1], "Capítulo I", 0), new(project.Pages[2], "La mañana", 1), new(project.Pages[4], "Capítulo II", 0) };
        project.Document.Layers = layers;
        project.Pages[2].Own.Skip = true; // its chapter leads to the next one
        await process.SplitAsync(new Dictionary<int, double> { [0] = 0.5 }, CancellationToken.None);
        await process.JoinAsync(new[] { 5, 6 }, null, CancellationToken.None);
        var target = In("rotulado" + layers + ".pdf");
        Assert.Equal(5, (await process.WriteAsync(target, null, CancellationToken.None)).Pages);

        using var document = PdfReader.Open(target, PdfDocumentOpenMode.Import);
        Assert.Equal(("El camión ñandú", "Núñez, José", 3), PdfLabels.Read(document));
        var first = document.Internals.Catalog.Elements.GetDictionary("/Outlines").Elements.GetDictionary("/First");
        (string, int) Said(PdfSharp.Pdf.PdfDictionary item)
        {
            var goesTo = ((PdfSharp.Pdf.Advanced.PdfReference)item.Elements.GetArray("/Dest").Elements[0]).ObjectID;
            return (item.Elements.GetString("/Title"), Enumerable.Range(0, document.PageCount).First(i => document.Pages[i].Reference.ObjectID == goesTo));
        }
        Assert.Equal(new[] { ("Capítulo I", 2), ("La mañana", 3), ("Capítulo II", 4) }, new[] { Said(first), Said(first.Elements.GetDictionary("/First")), Said(first.Elements.GetDictionary("/Next")) });
    }

    [Fact]
    public void AJpegSaysItsResolutionOnce()
    {
        var plain = new byte[] { 0xFF, 0xD8, 0xFF, 0xDB, 0, 3, 9 };
        var once = PageSplit.WithDpi(plain, 300);
        Assert.Equal(new byte[] { 1, 1, 44, 1, 44 }, once[13..18]);
        Assert.Equal(PageSplit.WithDpi(plain, 200), PageSplit.WithDpi(once, 200));
        Assert.Equal(plain[2..], once[20..]);
    }

    [Fact]
    public void OnlyPagesThatFollowEachOtherAreJoinedAndHowDependsOnTheDocument()
    {
        static OcrProject Of(params int[] turns) => new(true, turns.Select(t => new OcrProjectPage { File = "a.pdf", FoundType = PageType.Text, FoundTurns = t }).ToList(), new());
        var project = Of(0, 0, 0, 1, 1, 0, 0, 0);
        Assert.Null(project.PlacesToJoin(new[] { 3 }));
        Assert.Null(project.PlacesToJoin(new[] { 3, 5 }));
        Assert.Null(project.PlacesToJoin(Enumerable.Range(0, 7)));
        Assert.Equal(new[] { 3, 4 }, project.PlacesToJoin(new[] { 4, 3 }));
        var (turns, layout) = project.HowToJoin(new[] { 3, 4 });
        Assert.Equal(new[] { 0, 0 }, turns);
        Assert.Equal(new JoinLayout(false, false), layout);

        project.Join(3, new JoinedPages { File = "b.pdf", Parts = new[] { project.Pages[3], project.Pages[4] }, Turns = turns });
        Assert.Equal(new[] { 3, 4, 5 }, project.PlacesToJoin(new[] { 3, 5 })); // one more for the joined one
        Assert.True(project.SettingsOf(4).Skip);
        Assert.False(project.TurnedByItself(4));

        Assert.Equal(new JoinLayout(true, true), Of(1, 1, 1, 1, 1).HowToJoin(new[] { 1, 2 }).Layout); // scanned lying
        Assert.Equal(new JoinLayout(true, false), Of(3, 3, 3, 3, 3).HowToJoin(new[] { 1, 2 }).Layout);
        Assert.Equal(new[] { 1, 3 }, Of(1, 3, 1, 3).HowToJoin(new[] { 0, 1 }).Turns); // each side of the sheet its own way
        Assert.Equal(new[] { 0, 0 }, Of(1, 0, 0, 0).HowToJoin(new[] { 0, 1 }).Turns); // the other one may be a picture
        project = Of(1, 0, 0, 0);
        project.FixTurn(0, 0);
        Assert.Equal(new[] { 1, 0 }, project.HowToJoin(new[] { 0, 1 }).Turns);
    }

    [Fact]
    public void ThePicturesOfTheImagesGoSideBySideOrOneUnderAnother()
    {
        static ScanImage Dots(int width, int height, byte value) => new() { Width = width, Height = height, Rgb = Enumerable.Repeat(value, width * height * 3).ToArray() };
        static string Shown(ScanImage image) => image.Width + ":" + string.Concat(image.Rgb.Where((_, i) => i % 3 == 0));
        Assert.Equal("3:112112", Shown(PageJoin.Compose(new[] { Dots(2, 2, 1), Dots(1, 3, 2) }, stacked: false)));
        Assert.Equal("1:1122", Shown(PageJoin.Compose(new[] { Dots(2, 2, 1), Dots(1, 2, 2) }, stacked: true)));
    }

    [Theory]
    [InlineData("1-3, 8", "0,1,2,7")]
    [InlineData("9-", "8,9")]
    [InlineData("-2;2", "0,1")]
    [InlineData("11", null)]
    [InlineData("3-1", null)]
    [InlineData("a", null)]
    [InlineData("-", null)]
    [InlineData("", null)]
    public void PagesAreWrittenAsPeopleDo(string text, string expected)
    {
        var pages = OcrProject.ParsePages(text, 10);
        Assert.Equal(expected, pages == null ? null : string.Join(",", pages));
    }

    [Fact]
    public void PixelsTurnClockwise()
    {
        // 1 2 3 / 4 5 6
        var picture = new RgbPicture(new ScanImage { Width = 3, Height = 2, Rgb = Enumerable.Range(1, 6).SelectMany(i => new[] { (byte)i, (byte)i, (byte)i }).ToArray() });
        string Turned(int turns) { var t = picture.Turned(turns, 100); return t.Width + ":" + string.Concat(t.Rgb.Where((_, i) => i % 3 == 0)); }
        Assert.Equal(new[] { "3:123456", "2:415263", "3:654321", "2:362514" }, Enumerable.Range(0, 4).Select(Turned));
        var small = new RgbPicture(new ScanImage { Width = 4, Height = 2, Rgb = Enumerable.Repeat((byte)90, 24).ToArray(), Dpi = 300 }).Turned(0, 2);
        Assert.Equal((2, 1, 150.0, 90), (small.Width, small.Height, small.Dpi, small.Rgb[5]));
    }

    /// <summary>What Windows read in a sideways page of a magazine: its loose «o» counted as Spanish, and the page stayed on its side.</summary>
    [Theory]
    [InlineData("n cn Scn 0) 2.0 0 N O O o o o 0-, 09 0 o o c O 00 • o 0-3 o n 3 o m o cn 0 0 3 o 3 o x O 0 c o o o o o o", false)]
    [InlineData("ap euou p openus pp opepd pp 12.01190 oog -J9 ueypod ezalew et anua selsandsp ueqelsa sns ua ep", false)]
    [InlineData("la prosperidad a este país? ¿Es que la aristocracia del dinero no vale tanto como la de la sangre que ostenta sus vanos títulos", true)]
    [InlineData("It was a bright cold day in April, and the clerks were all at their desks as the bell of the old tower began to ring", true)]
    [InlineData("Enero 1.250 3.400 12,5 Febrero 1.300 3.100 11,9 Marzo 1.100 2.900 10,4", true)]
    [InlineData("12 14 3.400", false)]
    [InlineData("", false)]
    public void NoiseWithLooseLettersIsNotWriting(string text, bool writing) =>
        Assert.Equal(writing, ImageFolder.ReadsAsWriting(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)));

    /// <summary>Every page is an A4 sheet with some bars for lines, that says which one it is and how it was turned.</summary>
    [Fact]
    public async Task WhatWasDoneIsThereWhenTheDocumentIsOpenedAnotherDay()
    {
        var path = Scan(6);
        var engine = new FakeEngine();
        engine.Found[1] = 1;
        var kept = In("t/uno.trabajo");
        string text;
        using (var process = await OcrProcess.OpenAsync(engine, new[] { path }, new OcrSettings(), CancellationToken.None))
        {
            var project = process.Project;
            await process.PrepareAsync(Enumerable.Range(0, 6).ToList(), CancellationToken.None);
            project.Document.Paper = 2;
            project.OfType(PageType.Text).Thickness = 2;
            project.Pages[2].Own.Crop = new PageCrop(new PageBox(0.1, 0.2, 0.9, 0.8), 0);
            project.Pages[5].ChosenType = PageType.Picture;
            (project.Title, project.Author) = ("Un título", "");
            await process.SplitAsync(new Dictionary<int, double> { [0] = 0.4 }, CancellationToken.None);
            await process.JoinAsync(new[] { 4, 5 }, new JoinLayout(true, true), CancellationToken.None);
            await process.PrepareAsync(Enumerable.Range(0, 7).ToList(), CancellationToken.None);
            project.Pages[4].Own.Thickness = 0;
            project.Chapters = new() { new(project.Pages[1], "La mitad", 0), new(project.Unjoined(5), "La unida", 1) };
            Assert.True(project.IsPrepared);
            text = string.Join("|", project.Pages.Select(p => p.Reading?.Text));
            await process.SaveWorkAsync(kept, 3, CancellationToken.None);
        }

        // Moved and with another name it is the same document
        var moved = In("otro nombre.pdf");
        File.Move(path, moved);
        Assert.Equal(kept, In("t/uno.trabajo"));
        var before = engine.Reads;
        using var again = await OcrProcess.OpenAsync(engine, new[] { moved }, new OcrSettings(), CancellationToken.None);
        var work = SavedWork.Load(kept);
        Assert.True(await again.RestoreAsync(work, CancellationToken.None));
        var now = again.Project;
        Assert.Equal(3, work.Page);
        Assert.Equal(7, now.Pages.Count);
        Assert.True(now.IsPrepared);
        Assert.DoesNotContain(Enumerable.Range(0, 7), again.NeedsPreparing);
        Assert.Equal(before, engine.Reads);
        Assert.Equal(text, string.Join("|", now.Pages.Select(p => p.Reading?.Text)));
        Assert.Equal((2, 2, "Un título", ""), (now.Document.Paper, now.OfType(PageType.Text).Thickness, now.Title, now.Author));
        Assert.Equal((0.4, true), (now.Pages[1].Half.At, now.Pages[1].Half.Second));
        Assert.Equal(new PageCrop(new PageBox(0.1, 0.2, 0.9, 0.8), 0), now.Pages[3].Own.Crop);
        Assert.Equal(1, now.Pages[2].FoundTurns);
        Assert.Equal(PageType.Picture, now.Pages[6].ChosenType);
        Assert.Equal(new JoinLayout(true, true), now.Pages[4].Joined.Layout);
        Assert.Equal((4, 0), (now.Pages[5].PartOf, now.Pages[4].Own.Thickness));
        Assert.Equal(new[] { (1, "La mitad", 0), (4, "La unida", 1) }, now.Chapters.Select(c => (now.WhereIs(c.Page), c.Title, c.Level)));
        // And from there one can go back as before
        await again.MendAsync(new[] { 0 }, CancellationToken.None);
        Assert.Equal((6, 0.2), (now.Pages.Count, now.Pages[2].Own.Crop.Box.Top));

        // That of another document changes nothing
        using var other = await OcrProcess.OpenAsync(engine, new[] { Scan(3) }, new OcrSettings(), CancellationToken.None);
        Assert.False(await other.RestoreAsync(work, CancellationToken.None));
        Assert.Null(SavedWork.Load(In("no está")));
        File.WriteAllText(In("roto"), "nada");
        Assert.Throws<InvalidDataException>(() => SavedWork.Load(In("roto")));
    }

    [Fact]
    public async Task TheWorkOfSomeImagesIsKnownByTheirNamesAndWhatTheyHave()
    {
        string Folder(string name, byte extra)
        {
            Directory.CreateDirectory(In(name));
            foreach (var n in new[] { "1", "2", "3" }) File.WriteAllBytes(In(name + "/" + n + ".jpg"), FakeEngine.SmallJpeg.Append(extra).ToArray());
            return In(name);
        }
        List<string> Files(string name, byte extra) => Directory.GetFiles(Folder(name, extra)).Order().ToList();
        var files = Files("a", 1);
        Assert.Equal(SavedWork.KeyOf(files), SavedWork.KeyOf(Files("b", 1)));
        Assert.NotEqual(SavedWork.KeyOf(files), SavedWork.KeyOf(Files("c", 2)));
        Assert.NotEqual(SavedWork.KeyOf(files), SavedWork.KeyOf(files.Take(2).ToList()));

        var engine = new FakeEngine();
        using var process = await OcrProcess.OpenAsync(engine, files, new OcrSettings(), CancellationToken.None);
        await process.SplitAsync(new Dictionary<int, double> { [1] = 0.5 }, CancellationToken.None);
        await process.JoinAsync(new[] { 0, 1 }, null, CancellationToken.None);
        process.Languages = new[] { "en" };
        await process.PrepareAsync(Enumerable.Range(0, 4).ToList(), CancellationToken.None);
        await process.SaveWorkAsync(In("w"), 0, CancellationToken.None);
        using var again = await OcrProcess.OpenAsync(engine, files, new OcrSettings(), CancellationToken.None);
        Assert.True(await again.RestoreAsync(SavedWork.Load(In("w")), CancellationToken.None));
        Assert.Equal(new[] { "en" }, again.Languages);
        Assert.Equal(4, again.Project.Pages.Count);
        Assert.Equal(1, again.Project.Pages[0].Joined.Parts[1].Half.At * 2);
        Assert.True(again.Project.IsPrepared);
        Assert.False(again.NeedsPreparing(0));
    }

    sealed class FakeEngine : IPageEngine, IScanCodec
    {
        public static readonly byte[] SmallJpeg = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDABQODxIPDRQSEBIXFRQYHjIhHhwcHj0sLiQySUBMS0dARkVQWnNiUFVtVkVGZIhlbXd7gYKBTmCNl4x9lnN+gXz/2wBDARUXFx4aHjshITt8U0ZTfHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHz/wAARCAAIAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDdooooA//Z");
        public int Reads, Draws;
        public bool Refuses;
        public int AtOnce { get; init; } = 1;
        public int Now, MostAtOnce;
        public Func<int, TimeSpan> Delay;

        /// <summary>The turn each page was told that is the usual one.</summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> Likely = new();
        public readonly HashSet<int> Unreadable = new();

        /// <summary>The turn found out by reading each page, when none is asked for.</summary>
        public readonly Dictionary<int, int> Found = new();
        public readonly HashSet<int> Blank = new();

        /// <summary>The pages are wider than tall.</summary>
        public bool Lying;

        /// <summary>Nothing that can be compressed.</summary>
        public bool Noisy;

        /// <summary>What is written in each page, a line in each one.</summary>
        public Func<int, string[]> Written;
        public ISpelling Spelling { get; init; }

        public string Name => "El sistema";
        public IScanCodec Jpeg => this;
        public byte[] EncodeJpeg(byte[] rgb, int width, int height, bool gray, int quality) => SmallJpeg;
        public IReadOnlyList<string> Installed() => new[] { "es", "en" };

        public Task<IPageSource> OpenAsync(string path, CancellationToken ct)
        {
            if (Path.GetFileName(path) == "roto.jpg") throw new ArgumentException("no es una imagen");
            if (Refuses) throw new System.Runtime.InteropServices.COMException("0x80048040");
            if (!path.EndsWith(".pdf")) return Task.FromResult<IPageSource>(new Source(this, Path.GetFileNameWithoutExtension(path), new[] { 0.0 }));
            using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            var joined = document.Pages[0].Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject")?.Elements.ContainsKey("/P1") == true;
            return Task.FromResult<IPageSource>(new Source(this, joined ? "unida" : "pagina", document.Pages.Cast<PdfSharp.Pdf.PdfPage>().Select(p => p.MediaBox.Width / 72).ToArray(), joined ? document.Pages[0].MediaBox.Height / document.Pages[0].MediaBox.Width : 0));
        }

        sealed class Source(FakeEngine engine, string name, double[] widths, double ratio = 0) : IPageSource
        {
            public int PageCount => widths.Length;
            public double WidthInches(int page) => widths[page];

            public Task<PagePicture> DrawAsync(int page, int width, CancellationToken ct)
            {
                engine.Draws++;
                if (width <= 0) width = 620;
                var height = (int)Math.Round(ratio > 0 ? width * ratio : engine.Lying ? width * 595 / 842.0 : width * 842 / 595.0);
                var rgb = new byte[width * height * 3];
                Array.Fill(rgb, (byte)245);
                for (var y = engine.Blank.Contains(page) ? height : height / 10; y < height * 8 / 10; y++)
                    if (y / 12 % 3 == 0) for (var x = width / 8; x < width * 7 / 8; x++) if (x / 9 % 4 != 0) rgb.AsSpan((y * width + x) * 3, 3).Fill(20);
                if (engine.Noisy) new Random(1).NextBytes(rgb);
                return Task.FromResult<PagePicture>(new RgbPicture(new ScanImage { Rgb = rgb, Width = width, Height = height, Dpi = widths[page] > 0 ? 0 : 75 }));
            }

            public async Task<ReadPage> ReadAsync(int page, int width, ReadRequest request, CancellationToken ct)
            {
                Interlocked.Increment(ref engine.Reads);
                engine.Likely[page] = request.LikelyTurns;
                if (engine.Delay != null)
                {
                    lock (engine.Likely) engine.MostAtOnce = Math.Max(engine.MostAtOnce, ++engine.Now);
                    try { await Task.Delay(engine.Delay(page), CancellationToken.None); }
                    finally { lock (engine.Likely) engine.Now--; }
                }
                if (engine.Unreadable.Contains(page)) throw new InvalidOperationException("está rota");
                var turns = request.Turns ?? engine.Found.GetValueOrDefault(page);
                var words = new[] { widths[page] > 0 ? name + page : name, "giro" + turns }.Select((text, i) => new ScanWord { Text = text, X = 100 + i * 200, Y = 100, Width = 150, Height = 30 }).ToList();
                List<int> starts = null;
                if (engine.Written?.Invoke(page) is { } lines)
                {
                    (words, starts) = (new(), new());
                    for (var i = 0; i < lines.Length; i++)
                    {
                        starts.Add(words.Count);
                        var x = 60;
                        foreach (var word in lines[i].Split(' ')) { words.Add(new ScanWord { Text = word, X = x, Y = 60 + i * 20, Width = word.Length * 7, Height = 12 }); x += word.Length * 7 + 5; }
                    }
                }
                if (engine.Blank.Contains(page)) words.Clear();
                return new ReadPage { Reading = new PageReading { Text = string.Join(" ", words.Select(w => w.Text)), Words = words, LineStarts = starts, WordCount = 100, PixelWidth = 620, Turns = turns, Language = "es", LanguageName = "español", Confident = true } };
            }

            public void Dispose() { }
        }
    }
}
