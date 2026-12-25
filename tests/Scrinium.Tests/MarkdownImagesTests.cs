using System.Net;
using System.Net.Http;
using System.Text;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Xunit;

public sealed class MarkdownImagesTests
{
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    sealed class Images : HttpMessageHandler
    {
        public readonly List<string> Asked = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri.AbsolutePath;
            lock (Asked) Asked.Add(path);
            HttpResponseMessage answer = path switch
            {
                "/a.png" or "/b.png" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) }, // no type: known by its bytes
                "/page.html" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>not an image</html>", Encoding.UTF8, "image/png") },
                "/huge.jpg" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[MarkdownImages.MaxImageBytes + 10]) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
            return Task.FromResult(answer);
        }
    }

    static FetchedArticle Article(string html) => new() { Title = "Prueba", Html = html };

    [Fact]
    public async Task TheImagesGoAtTheEndAndTheTextKeepsAReference()
    {
        var handler = new Images();
        var html = "<p>Uno</p><p><img src=\"/a.png\" alt=\"Primera\" title=\"Su título\"></p><p>Dos</p><img src=\"https://cdn.example.com/b.png\" alt=\"Segunda\">"
                   + "<img src=\"/a.png\" alt=\"Repetida\"><img src=\"/missing.png\" alt=\"Falta\"><img src=\"/page.html\" alt=\"Falsa\"><img src=\"/huge.jpg\" alt=\"Enorme\">";
        var md = await MarkdownExport.FromArticleAsync(Article(html), "https://blog.example.com/post", new HttpClient(handler));

        Assert.Contains("![Primera][aq-img-1]", md);
        Assert.Contains("![Segunda][aq-img-2]", md);
        Assert.Contains("![Repetida][aq-img-1]", md);
        Assert.Contains("![Falta](/missing.png)", md); // the article was not sanitized here, so it keeps its relative address
        Assert.Contains("![Falsa](/page.html)", md);
        Assert.Contains("![Enorme](/huge.jpg)", md);
        Assert.Single(handler.Asked, p => p == "/a.png"); // each address once
        Assert.DoesNotContain("scrinium.invalid", md);

        var lines = md.TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        Assert.Equal("[aq-img-2]: data:image/png;base64," + Convert.ToBase64String(Png), lines[^1]);
        Assert.Equal("[aq-img-1]: data:image/png;base64," + Convert.ToBase64String(Png) + " \"Su título\"", lines[^2]);
        Assert.True(md.IndexOf("Dos", StringComparison.Ordinal) < md.IndexOf("[aq-img-1]:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutImagesTheNoteIsTheSameAsBefore()
    {
        var article = Article("<p>Solo texto</p>");
        var md = await MarkdownExport.FromArticleAsync(article, "https://blog.example.com/post", new HttpClient(new Images()));
        Assert.Equal(MarkdownExport.FromArticle(article, "https://blog.example.com/post").Split("capturado:")[0], md.Split("capturado:")[0]);
    }

    [Fact]
    public void TheNoteShowsItsEmbeddedImagesButNotADataLink()
    {
        var md = "# T\n\n![Foto][aq-img-1] y [un enlace](data:text/html;base64,PHNjcmlwdD4=)\n\n[aq-img-1]: data:image/png;base64," + Convert.ToBase64String(Png) + "\n";
        var page = MarkdownView.ToPage(md, "t");
        Assert.Contains("<img src=\"data:image/png;base64,", page);
        Assert.DoesNotContain("data:text/html", page);
        Assert.Contains("<img src=\"data:image/png;base64,", MarkdownView.ToArticleBody(md, "file:///C:/Inbox/"));
    }

    [Fact]
    public void TheIndexDoesNotSeeTheImageData()
    {
        var md = "# Título\n\nTexto con ![foto][aq-img-1].\n\n[otra]: https://example.com\n[aq-img-1]: data:image/png;base64,iVBORw0KGgoAAAA \"pie\"\r\n[aq-img-2]: data:image/jpeg;base64,/9j/4AAQ\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(md));
        var text = new PlainTextExtractor().Extract(stream, "nota.md");
        Assert.Contains("Texto con ![foto][aq-img-1].", text);
        Assert.Contains("[otra]: https://example.com", text);
        Assert.DoesNotContain("base64", text);
        using var other = new MemoryStream(Encoding.UTF8.GetBytes(md));
        Assert.Contains("base64", new PlainTextExtractor().Extract(other, "nota.txt")); // only Markdown is filtered
    }

    [Fact]
    public void APreviewCutKeepsTheImages()
    {
        var md = new string('a', 100) + "\n\n[aq-img-1]: data:image/png;base64," + new string('B', 500) + "\n";
        var cut = MarkdownImages.Shorten(md, 50);
        Assert.StartsWith(new string('a', 50) + "\n\n[aq-img-1]: data:image/png;base64,", cut);
        Assert.EndsWith(new string('B', 500) + "\n", cut);
        Assert.Equal(new string('x', 10), MarkdownImages.Shorten(new string('x', 20), 10));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0 }, null, "image/jpeg")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "application/octet-stream", "image/webp")]
    [InlineData(new byte[] { 0x3C, 0x68, 0x74, 0x6D, 0x6C, 0x3E, 0, 0, 0, 0, 0, 0 }, "image/png", null)]
    public void AnImageIsKnownByItsBytes(byte[] bytes, string declared, string expected) => Assert.Equal(expected, MarkdownImages.ImageType(bytes, declared));
}
