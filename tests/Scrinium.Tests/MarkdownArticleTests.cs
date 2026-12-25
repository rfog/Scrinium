using Scrinium.Feeds;
using Xunit;

public sealed class MarkdownArticleTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-mdarticle-" + Guid.NewGuid().ToString("N"));

    public MarkdownArticleTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    const string Capture = "---\ntitulo: \"Original title\"\nurl: https://example.com/articulo\nfuente: Phys.org\nautor: Sandee Oster\npublicado: 2026-11-05\n---\n\n" +
                           "# Título traducido\n\n![Un pie](https://example.com/foto.jpg \"Pie\")\n\nTexto con **negrita** y una lista:\n\n- uno\n- dos\n";

    [Fact]
    public void ASavedArticleKeepsItsFormattingImagesAndHeader()
    {
        var entry = MarkdownArticle.FromText(Capture, Path.Combine(_root, "nota_ES.md"));
        Assert.Equal("Título traducido", entry.Title); // the note's own heading, translated; the YAML one is the original
        Assert.Equal("https://example.com/articulo", entry.Link);
        Assert.Equal("Phys.org", entry.SourceName);
        Assert.Equal("Sandee Oster", entry.Author);
        Assert.Equal(new DateTime(2026, 11, 5), entry.Published!.Value.Date);
        Assert.Contains("<img src=\"https://example.com/foto.jpg\"", entry.ContentHtml);
        Assert.Contains("<strong>negrita</strong>", entry.ContentHtml);
        Assert.Contains("<li>uno</li>", entry.ContentHtml);
        Assert.DoesNotContain("Título traducido", entry.ContentHtml); // printed once, in the header
        Assert.DoesNotContain("titulo:", entry.ContentHtml);

        var page = ArticleHtmlBuilder.Build(entry, "");
        Assert.Contains("5 noviembre 2026</p>", page); // a day without a time of its own
        Assert.Contains("class=\"dp-link\"", page); // so a summary of the PDF finds where it came from
        Assert.Contains("<img src=\"https://example.com/foto.jpg\"", page);
    }

    [Fact]
    public void AnImageNextToTheNoteIsFoundThere()
    {
        var entry = MarkdownArticle.FromText("# T\n\n![](<fotos/a b.png>)\n\n[otra](otra.md)", Path.Combine(_root, "nota.md"));
        var folder = new Uri(_root + Path.DirectorySeparatorChar).AbsoluteUri;
        Assert.Contains("src=\"" + folder + "fotos/a%20b.png\"", entry.ContentHtml);
    }

    [Fact]
    public void ANoteWithoutHeaderTakesItsTitleFromTheFile()
    {
        var entry = MarkdownArticle.FromText("Solo texto.", Path.Combine(_root, "Mi nota.md"), new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal("Mi nota", entry.Title);
        Assert.Equal("", entry.Link);
        Assert.Equal("Documento", entry.SourceName);
        Assert.Equal(2026, entry.Published!.Value.Year);
    }

    [Fact]
    public void ASummaryKeepsItsLinksAndFormulas()
    {
        var summary = "---\nurl: scrinium://doc/abc\n---\n\n# Resumen\n\nLa suma \\( a_1 + b_1 \\).\n\n**Documento:** <scrinium://doc/abc>\n";
        var entry = MarkdownArticle.FromText(summary, Path.Combine(_root, "r.md"));
        Assert.Equal("", entry.Link); // not a web page
        Assert.Contains("href=\"scrinium://doc/abc\"", entry.ContentHtml);
        Assert.Contains("<math", entry.ContentHtml);
    }

    [Theory]
    [InlineData("![x](javascript:alert(1))")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("[x](file:///C:/Windows/win.ini)")]
    public void NothingDangerousGetsThrough(string written)
    {
        var html = MarkdownArticle.FromText("# T\n\n" + written, Path.Combine(_root, "n.md")).ContentHtml;
        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void ItReadsTheFile()
    {
        var path = Path.Combine(_root, "c.md");
        File.WriteAllText(path, Capture);
        Assert.Equal("Título traducido", MarkdownArticle.FromFile(path).Title);
    }
}
