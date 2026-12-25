using System.Net;
using System.Net.Http;
using System.Text;
using Scrinium.Feeds;
using Xunit;

public sealed class ArticleMediaTests
{
    [Theory]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ?rel=0", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/embed/videoseries?list=PL123", "https://www.youtube.com/playlist?list=PL123")]
    [InlineData("https://player.vimeo.com/video/76979871?h=8272103f6e", "https://vimeo.com/76979871")]
    [InlineData("https://www.dailymotion.com/embed/video/x8abc12", "https://www.dailymotion.com/video/x8abc12")]
    [InlineData("https://player.twitch.tv/?video=v123456&parent=example.com", "https://www.twitch.tv/videos/123456")]
    [InlineData("https://embed.ted.com/talks/ken_robinson_says_schools_kill_creativity", "https://www.ted.com/talks/ken_robinson_says_schools_kill_creativity")]
    [InlineData("https://www.youtube.com/embed/no", null)]
    [InlineData("https://www.facebook.com/plugins/page.php?href=x", null)]
    [InlineData("https://ads.example.com/frame", null)]
    public void APlayerGivesThePageWhereTheVideoIsWatched(string player, string expected) => Assert.Equal(expected, ArticleMedia.WatchAddress(player));

    [Fact]
    public void AVideoPlayerBecomesALinkAndOtherFramesAreLeftForTheSanitizer()
    {
        var html = ArticleMedia.ReplaceVideos(
            "<p>Antes</p><div class=\"wrap\"><iframe src=\"//www.youtube.com/embed/dQw4w9WgXcQ\"></iframe></div>"
            + "<iframe data-src=\"https://player.vimeo.com/video/76979871\" src=\"about:blank\"></iframe>"
            + "<video controls poster=\"p.jpg\"><source src=\"/media/clip.mp4\" type=\"video/mp4\"></video>"
            + "<iframe src=\"https://ads.example.com/frame\"></iframe>", "https://blog.example.com/post/1");
        Assert.Contains("▶ Vídeo:<br><a href=\"https://www.youtube.com/watch?v=dQw4w9WgXcQ\">https://www.youtube.com/watch?v=dQw4w9WgXcQ</a>", html);
        Assert.Contains("https://vimeo.com/76979871", html);
        Assert.Contains("https://blog.example.com/media/clip.mp4", html);
        Assert.Contains("ads.example.com", html);
        Assert.DoesNotContain("youtube.com/embed", html);
    }

    [Fact]
    public void AnImageThatOnlyLoadsFromAScriptGetsItsAddress()
    {
        var html = ArticleMedia.FixLazyImages(
            "<html><body><img src=\"data:image/gif;base64,R0lGOD\" data-src=\"https://cdn.example.com/a.jpg\">"
            + "<img data-srcset=\"https://cdn.example.com/b-400.jpg 400w, https://cdn.example.com/b-1200.jpg 1200w\">"
            + "<picture><source srcset=\"https://cdn.example.com/c.webp\"><img alt=\"c\"></picture>"
            + "<img src=\"https://cdn.example.com/ok.jpg\" data-src=\"https://cdn.example.com/other.jpg\"></body></html>");
        Assert.Contains("src=\"https://cdn.example.com/a.jpg\"", html);
        Assert.Contains("src=\"https://cdn.example.com/b-1200.jpg\"", html);
        Assert.Contains("src=\"https://cdn.example.com/c.webp\"", html);
        Assert.Contains("src=\"https://cdn.example.com/ok.jpg\"", html);
    }

    [Fact]
    public void APictureBecomesItsImageSoTheSanitizerKeepsIt()
    {
        var html = ArticleMedia.FixLazyImages("<html><body><figure><picture><source srcset=\"https://cdn.example.com/x-1200.jpg 1200w\">"
                                              + "<img src=\"https://cdn.example.com/x-900.jpg\" alt=\"Satélites\"></picture><figcaption>Pie</figcaption></figure></body></html>");
        Assert.DoesNotContain("<picture", html);
        var clean = FullArticleFetcher.Sanitize(html, "https://www.example.com/a");
        Assert.Contains("src=\"https://cdn.example.com/x-900.jpg\"", clean);
        Assert.Contains("Pie", clean);
    }

    [Fact]
    public void TheCaptureShowsWhereItComesFromAndItsPdfDoesNotRepeatIt()
    {
        var md = MarkdownExport.FromArticle(new FetchedArticle { Title = "Título", Html = "<p>Texto del artículo.</p>" }, "https://www.example.com/a?b=1");
        Assert.Matches(@"# Título\r?\n\r?\nFuente:  \r?\n<https://www\.example\.com/a\?b=1>\r?\n\r?\nTexto del artículo\.", md);
        var entry = MarkdownArticle.FromText(md, Path.Combine(Path.GetTempPath(), "nota.md"));
        Assert.Equal("https://www.example.com/a?b=1", entry.Link);
        Assert.DoesNotContain("Fuente:", entry.ContentHtml);
        Assert.Contains("https://www.example.com/a?b=1", MarkdownView.ToPage(md, "nota.md"));
    }

    [Theory]
    [InlineData("<p>Texto</p>", true)]
    [InlineData("<p><img src=\"https://i.blogs.es/00f524/camara/500_333.jpeg\"></p>", false)] // the same picture in another size
    [InlineData("<p><img src=\"https://static.example.com/dam/x/hero.jpg?w=600\"></p>", true)]
    [InlineData("<p><img src=\"https://i.blogs.es/9823a8/papel/375_142.jpeg\" srcset=\"\"></p>", true)] // an empty srcset is not the lead image
    public void TheLeadImageGoesOnTopWhenTheArticleDoesNotShowIt(string article, bool added)
    {
        var html = ArticleMedia.AddLeadImage(article, "https://i.blogs.es/00f524/camara/840_560.jpeg", "Título");
        Assert.Equal(added, html.StartsWith("<figure class=\"aq-lead\"><img src=\"https://i.blogs.es/00f524/camara/840_560.jpeg\" alt=\"Título\">"));
    }

    [Fact]
    public void ASiteLogoIsNotALeadImage() =>
        Assert.Equal("<p>x</p>", ArticleMedia.AddLeadImage("<p>x</p>", "https://example.com/img/logo-share.png", "t"));

    [Fact]
    public async Task ACapturedPageKeepsItsLeadImageAndItsVideosAsLinks()
    {
        var words = string.Concat(Enumerable.Repeat("Un párrafo largo del artículo, con frases, comas y bastante texto para que Readability lo tome por el cuerpo. ", 6));
        var page = "<html><head><title>Una entrada</title><meta property=\"og:image\" content=\"https://cdn.example.com/hero/1200.jpg\"></head><body>"
                   + "<header><nav><a href=\"/\">Inicio</a></nav><img src=\"https://cdn.example.com/hero/800.jpg\"></header>"
                   + "<article><h1>Una entrada</h1><p>" + words + "</p>"
                   + "<div class=\"video-embed\"><iframe width=\"560\" height=\"315\" src=\"https://www.youtube.com/embed/dQw4w9WgXcQ\" allowfullscreen></iframe></div>"
                   + "<p>" + words + "</p><p><img data-src=\"https://cdn.example.com/body.jpg\" src=\"data:image/gif;base64,R0lGOD\" alt=\"Dentro\"></p><p>" + words + "</p></article>"
                   + "<footer>Pie</footer></body></html>";
        var http = new HttpClient(new FixedPage(page));
        var article = await new FullArticleFetcher(http).FetchPageAsync("https://blog.example.com/entrada");
        var markdown = MarkdownExport.FromArticle(article, "https://blog.example.com/entrada");

        Assert.Contains("![Una entrada](https://cdn.example.com/hero/1200.jpg)", markdown);
        Assert.Contains("https://cdn.example.com/body.jpg", markdown);
        Assert.Matches(@"▶ Vídeo: *\r?\nhttps://www\.youtube\.com/watch\?v=dQw4w9WgXcQ", markdown);
        Assert.DoesNotContain("iframe", markdown);
    }

    [Fact]
    public async Task ASiteThatOnlyAdmitsBrowsersIsSaidSo()
    {
        using var http = new HttpClient(new Challenge());
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new FullArticleFetcher(http).FetchPageAsync("https://news.example.com/articulo"));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.StartsWith("news.example.com solo deja entrar a navegadores", error.Message);
        Assert.Contains("PDF en el Inbox", error.Message);
    }

    sealed class Challenge : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("Just a moment...") };
            response.Headers.Add("cf-mitigated", "challenge");
            return Task.FromResult(response);
        }
    }

    sealed class FixedPage : HttpMessageHandler
    {
        readonly string _html;
        public FixedPage(string html) { _html = html; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_html, Encoding.UTF8, "text/html") });
    }
}
