using System.IO.Compression;
using System.Text;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Xunit;

/// <summary>The thumbnails of PDF and ePub: the cover of an ePub, and how a base's store follows its index (made, kept, reused after a move, removed, retried).</summary>
public sealed class ThumbnailTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-thumbs-" + Guid.NewGuid().ToString("N"));
    readonly string _base;
    readonly IndexDefinition _definition;
    readonly IndexCatalog _catalog;
    readonly FakeRenderer _renderer = new FakeRenderer();
    bool _automatic = true;

    public ThumbnailTests()
    {
        _base = Directory.CreateDirectory(Path.Combine(_dir, "base")).FullName;
        var inbox = Directory.CreateDirectory(Path.Combine(_dir, "Inbox")).FullName;
        _definition = new IndexDefinition { Name = "Libros", BaseRoot = _base, PortableId = "{Nube}/Libros" };
        _catalog = new IndexCatalog(() => new[] { _definition }, () => Path.Combine(_dir, "indexes"), new FolderIndexer(ExtractorRegistry.CreateDefault()),
            ExtractorRegistry.CreateDefault(), () => inbox)
        {
            Thumbnails = new ThumbnailMaker(_renderer),
            ThumbnailsAutomatic = () => _automatic,
        };
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    sealed class FakeRenderer : IThumbnailRenderer
    {
        public int Pdfs, Images;
        public bool Unavailable;
        public HashSet<string> Broken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Task<byte[]> RenderPdfAsync(string path, int maxSide, CancellationToken ct)
        {
            Interlocked.Increment(ref Pdfs);
            if (Unavailable) throw new DrawingUnavailableException("no arranca");
            if (Broken.Contains(Path.GetFileName(path))) throw new InvalidOperationException("PDF dañado");
            return Task.FromResult(Encoding.UTF8.GetBytes("page:" + Path.GetFileName(path) + ":" + maxSide));
        }

        public byte[] ShrinkImage(byte[] image, int maxSide)
        {
            Interlocked.Increment(ref Images);
            return Encoding.UTF8.GetBytes("cover:" + Encoding.UTF8.GetString(image));
        }
    }

    static readonly string Container = "<?xml version=\"1.0\"?><container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles><rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>";

    /// <summary>A small ePub: its package lists <paramref name="manifest"/> and holds each image file with its own name as content.</summary>
    string Epub(string relative, string manifest, string metadata = "", params string[] images)
    {
        var path = Path.Combine(_base, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, string text) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
            Add("mimetype", "application/epub+zip");
            Add("META-INF/container.xml", Container);
            Add("OEBPS/content.opf", "<?xml version=\"1.0\"?><package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\"><metadata>" + metadata + "</metadata><manifest>" +
                "<item id=\"t\" href=\"text/ch1.xhtml\" media-type=\"application/xhtml+xml\"/>" + manifest + "</manifest><spine><itemref idref=\"t\"/></spine></package>");
            Add("OEBPS/text/ch1.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>Érase una vez un libro de prueba.</p></body></html>");
            foreach (var image in images) Add(image, image);
        }
        return path;
    }

    string Pdf(string relative, string text)
    {
        var path = Path.Combine(_base, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var document = new PdfSharp.Pdf.PdfDocument();
        var page = document.AddPage();
        // A drawing, not text: text would need a font resolver. The width makes each PDF different, and so its content hash
        using (var graphics = PdfSharp.Drawing.XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(PdfSharp.Drawing.XBrushes.Black, 40, 60, 10 + text.Length * 3, 20);
        document.Info.Title = text;
        document.Save(path);
        return path;
    }

    static string Text(byte[] bytes) => bytes == null ? null : Encoding.UTF8.GetString(bytes);

    [Fact]
    public void AnEpubGivesTheImageItDeclaresAsCoverOrElseItsFirstImage()
    {
        var three = Epub("a.epub", "<item id=\"i1\" href=\"images/logo.png\" media-type=\"image/png\"/><item id=\"c\" href=\"images/portada.jpg\" media-type=\"image/jpeg\" properties=\"cover-image\"/>",
            "", "OEBPS/images/logo.png", "OEBPS/images/portada.jpg");
        Assert.Equal("OEBPS/images/portada.jpg", Text(EpubCover.Read(three)));

        var two = Epub("b.epub", "<item id=\"i1\" href=\"../img/a.png\" media-type=\"image/png\"/><item id=\"tapa\" href=\"../img/b.png\" media-type=\"image/png\"/>",
            "<meta name=\"cover\" content=\"tapa\"/>", "img/a.png", "img/b.png");
        Assert.Equal("img/b.png", Text(EpubCover.Read(two)));

        var first = Epub("c.epub", "<item id=\"x\" href=\"images/dibujo%201.gif\" media-type=\"image/gif\"/>", "", "OEBPS/images/dibujo 1.gif");
        Assert.Equal("OEBPS/images/dibujo 1.gif", Text(EpubCover.Read(first)));

        Assert.Null(EpubCover.Read(Epub("d.epub", "")));
    }

    [Fact]
    public async Task UpdatingTheIndexMakesTheThumbnailsOnceAndKeepsThemBesideTheIndexes()
    {
        var pdf = Pdf("informes/a.pdf", "Primer informe");
        var epub = Epub("libros/b.epub", "<item id=\"c\" href=\"cover.jpg\" media-type=\"image/jpeg\" properties=\"cover-image\"/>", "", "OEBPS/cover.jpg");
        File.WriteAllText(Path.Combine(_base, "nota.txt"), "sin miniatura");

        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Equal(1, _renderer.Pdfs);
        Assert.Equal(1, _renderer.Images);
        var store = _catalog.ThumbnailStoreFor(_definition);
        Assert.Equal(Path.Combine(_dir, "indexes", "Thumbnails"), Path.GetDirectoryName(store.FilePath));
        Assert.Equal(2, store.Headers().Count);
        Assert.Equal("page:a.pdf:" + ThumbnailFormat.MaxSide, Text(await _catalog.GetThumbnailAsync(pdf, false, CancellationToken.None)));
        Assert.Equal("cover:OEBPS/cover.jpg", Text(await _catalog.GetThumbnailAsync(epub, false, CancellationToken.None)));

        // Nothing changed: nothing is drawn again; a rebuild of the index keeps them too
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        await _catalog.UpdateAsync(_definition, true, null, CancellationToken.None);
        Assert.Equal(1, _renderer.Pdfs);
        Assert.Equal(1, _renderer.Images);
    }

    [Fact]
    public async Task AMovedFileTakesItsPictureAndADeletedOneLosesIt()
    {
        var pdf = Pdf("a.pdf", "Contrato de alquiler");
        var other = Pdf("b.pdf", "Otro documento distinto");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Equal(2, _renderer.Pdfs);

        Directory.CreateDirectory(Path.Combine(_base, "archivo"));
        var moved = Path.Combine(_base, "archivo", "contrato.pdf");
        File.Move(pdf, moved);
        File.Delete(other);
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);

        Assert.Equal(2, _renderer.Pdfs); // the moved one reused its picture by content hash
        var keys = _catalog.ThumbnailStoreFor(_definition).Headers().Keys.ToList();
        Assert.Equal(new[] { IndexSchema.MakeKey("archivo/contrato.pdf") }, keys);
        Assert.Equal("page:a.pdf:" + ThumbnailFormat.MaxSide, Text(await _catalog.GetThumbnailAsync(moved, false, CancellationToken.None)));
    }

    [Fact]
    public async Task AMoveSeenOnlyInItsFoldersReusesThePictureBySizeAndDate()
    {
        var pdf = Pdf("origen/a.pdf", "Factura de la luz");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        var moved = Path.Combine(Directory.CreateDirectory(Path.Combine(_base, "destino")).FullName, "a.pdf");
        File.Move(pdf, moved);

        await _catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(pdf, moved) }, moved: true);

        Assert.Equal(1, _renderer.Pdfs);
        Assert.Equal(new[] { IndexSchema.MakeKey("destino/a.pdf") }, _catalog.ThumbnailStoreFor(_definition).Headers().Keys.ToList());
    }

    /// <summary>Once the PDF engine of Windows is stuck no PDF can be drawn: they are not to be noted as without picture for good.</summary>
    [Fact]
    public async Task WhatWaitsForAnEngineThatDoesNotStartIsMadeInTheNextPass()
    {
        var file = Pdf("bueno.pdf", "Se puede leer");
        _renderer.Unavailable = true;
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Null(await _catalog.GetThumbnailAsync(file, true, CancellationToken.None));
        Assert.Empty(_catalog.ThumbnailStoreFor(_definition).Headers());

        _renderer.Unavailable = false;
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.NotNull(await _catalog.GetThumbnailAsync(file, false, CancellationToken.None));
    }

    [Fact]
    public async Task AFailureIsNotRetriedOnEveryPassButCompletingTriesItAgain()
    {
        var broken = Pdf("roto.pdf", "No se puede leer");
        _renderer.Broken.Add("roto.pdf");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Equal(1, _renderer.Pdfs);
        Assert.Null(await _catalog.GetThumbnailAsync(broken, true, CancellationToken.None)); // noted as without picture: the list does not retry it
        Assert.Equal(1, _renderer.Pdfs);

        _renderer.Broken.Clear();
        var result = await _catalog.UpdateThumbnailsAsync(_definition, retryFailed: true, redoAll: false, null, CancellationToken.None);
        Assert.Equal(1, result.Made);
        Assert.NotNull(await _catalog.GetThumbnailAsync(broken, false, CancellationToken.None));

        var redo = await _catalog.UpdateThumbnailsAsync(_definition, retryFailed: false, redoAll: true, null, CancellationToken.None);
        Assert.Equal(1, redo.Made);
        Assert.Equal(3, _renderer.Pdfs);
    }

    [Fact]
    public async Task TheListMakesWhatIsMissingAndAChangedFileGetsANewPicture()
    {
        _automatic = false;
        var pdf = Pdf("nuevo.pdf", "Recién llegado");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Equal(0, _renderer.Pdfs);
        Assert.Null(await _catalog.GetThumbnailAsync(pdf, false, CancellationToken.None));

        Assert.NotNull(await _catalog.GetThumbnailAsync(pdf, true, CancellationToken.None));
        Assert.NotNull(await _catalog.GetThumbnailAsync(pdf, true, CancellationToken.None));
        Assert.Equal(1, _renderer.Pdfs);

        File.SetLastWriteTimeUtc(pdf, DateTime.UtcNow.AddMinutes(5));
        Assert.Null(await _catalog.GetThumbnailAsync(pdf, false, CancellationToken.None));
        Assert.NotNull(await _catalog.GetThumbnailAsync(pdf, true, CancellationToken.None));
        Assert.Equal(2, _renderer.Pdfs);
    }

    [Fact]
    public async Task AFileOnlyInTheCloudIsNotRead()
    {
        var pdf = Pdf("nube.pdf", "Está en la nube");
        _catalog.Thumbnails.IsCloudPlaceholder = path => path.EndsWith("nube.pdf", StringComparison.OrdinalIgnoreCase);
        var result = await _catalog.UpdateThumbnailsAsync(_definition, false, false, null, CancellationToken.None);
        Assert.Null(result); // no index yet: the index says which files there are

        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Equal(0, _renderer.Pdfs);
        Assert.Null(await _catalog.GetThumbnailAsync(pdf, true, CancellationToken.None));
        Assert.Equal(0, _renderer.Pdfs);
        Assert.Empty(_catalog.ThumbnailStoreFor(_definition).Headers()); // nothing noted: it is made once the file is on disk
    }

    string Zip(string relative, params string[] entries)
    {
        var path = Path.Combine(_base, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in entries) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(name); }
        return path;
    }

    [Fact]
    public void OfficeOpenDocumentAndComicsGiveThePreviewTheyCarry()
    {
        Assert.Equal("Thumbnails/thumbnail.png", Text(EmbeddedPreview.Read(Zip("a.odt", "content.xml", "Thumbnails/thumbnail.png"))));
        Assert.Equal("docProps/thumbnail.jpeg", Text(EmbeddedPreview.Read(Zip("b.docx", "word/document.xml", "docProps/thumbnail.jpeg"))));
        Assert.Null(EmbeddedPreview.Read(Zip("c.docx", "word/document.xml", "docProps/thumbnail.wmf"))); // a metafile is left out
        Assert.Null(EmbeddedPreview.Read(Zip("d.xlsx", "xl/workbook.xml")));
        // A comic's first page by natural order: page 2 comes before page 10, and the Mac's leftovers do not count
        Assert.Equal("pag 2.jpg", Text(EmbeddedPreview.Read(Zip("e.cbz", "pag 10.jpg", "__MACOSX/._pag 1.jpg", "pag 2.jpg", "info.txt"))));
        Assert.Equal(ThumbnailKind.Image, ThumbnailFormat.KindOf("foto.HEIC"));
        Assert.Equal(ThumbnailKind.None, ThumbnailFormat.KindOf("nota.txt"));
    }

    [Fact]
    public async Task ImagesAndDocumentsWithAPreviewGetOneToo()
    {
        var photo = Path.Combine(_base, "foto.png");
        File.WriteAllText(photo, "PNG");
        var odt = Zip("carta.odt", "content.xml", "Thumbnails/thumbnail.png");
        Assert.Equal("cover:PNG", Text(await _catalog.GetThumbnailAsync(photo, true, CancellationToken.None)));
        Assert.Equal("cover:Thumbnails/thumbnail.png", Text(await _catalog.GetThumbnailAsync(odt, true, CancellationToken.None)));
        Assert.Equal(2, _renderer.Images);
    }

    [Fact]
    public async Task AFileSavedFromTheAppGetsItsNewPictureAndOnlyThatOne()
    {
        _automatic = false;
        var pdf = Pdf("a.pdf", "Antes de anotar");
        Pdf("b.pdf", "Otro de la misma carpeta, sin miniatura todavía");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.NotNull(await _catalog.GetThumbnailAsync(pdf, true, CancellationToken.None));
        Assert.Equal(1, _renderer.Pdfs);

        _automatic = true;
        File.SetLastWriteTimeUtc(pdf, DateTime.UtcNow.AddMinutes(1)); // saved with notes
        await _catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(pdf, pdf) }, moved: false);

        Assert.Equal(2, _renderer.Pdfs); // a.pdf again; b.pdf waits for the next index update
        var rows = _catalog.ThumbnailStoreFor(_definition).Headers();
        Assert.Equal(new FileInfo(pdf).LastWriteTimeUtc.Ticks, rows[IndexSchema.MakeKey("a.pdf")].Ticks);
        Assert.False(rows.ContainsKey(IndexSchema.MakeKey("b.pdf")));
    }

    [Fact]
    public async Task RemovingTheBaseDeletesItsThumbnails()
    {
        Pdf("a.pdf", "Algo");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        var store = _catalog.ThumbnailStoreFor(_definition);
        Assert.True(store.Exists);
        Assert.True(_catalog.DeleteIndexOf(_definition, out _) > 0);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task RemovingTheBaseDeletesItsThumbnailsEvenWithoutIndex()
    {
        Pdf("a.pdf", "Algo");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        var store = _catalog.ThumbnailStoreFor(_definition);
        Directory.Delete(_catalog.DirectoryFor(_definition), true); // by hand, from the Explorer
        Assert.True(store.Exists);
        Assert.True(_catalog.DeleteIndexOf(_definition, out _) > 0);
        Assert.False(File.Exists(store.FilePath));
        Assert.Equal(0, _catalog.DeleteIndexOf(_definition, out _));
    }

    [Fact]
    public async Task MovingTheIndexStoreTakesTheThumbnails()
    {
        Pdf("a.pdf", "Algo");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        var target = Path.Combine(_dir, "otro-sitio");
        await IndexStorage.MoveAsync(Path.Combine(_dir, "indexes"), target, null, CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(target, "Thumbnails", Path.GetFileName(_catalog.ThumbnailStoreFor(_definition).FilePath))));
        Assert.False(Directory.Exists(Path.Combine(_dir, "indexes", "Thumbnails")));
    }
}
