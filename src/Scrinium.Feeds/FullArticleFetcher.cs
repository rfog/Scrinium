using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using SmartReader;

namespace Scrinium.Feeds;

/// <summary>
/// Downloads the original page of a feed entry whose RSS only carries a summary, extracts the article body
/// (Readability algorithm, via SmartReader) and sanitizes it before it goes into the PDF or the preview.
/// </summary>
public sealed class FetchedArticle
{
    public string Title { get; set; }
    public string Author { get; set; }
    public DateTime? Published { get; set; }
    public string SiteName { get; set; }
    public string Html { get; set; }
}

public sealed class FullArticleFetcher
{
    const long MaxPageBytes = 10 * 1024 * 1024;

    readonly HttpClient _http;

    public FullArticleFetcher(HttpClient http) { _http = http; }

    /// <summary>Returns the sanitized article HTML. Throws <see cref="InvalidOperationException"/> when no article could be found.</summary>
    public async Task<string> FetchAsync(string url, CancellationToken ct = default) => (await FetchPageAsync(url, ct).ConfigureAwait(false)).Html;

    /// <summary>The article of a page with its title and byline (used to save a web page as a document).</summary>
    public async Task<FetchedArticle> FetchPageAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new InvalidOperationException("La entrada no tiene una dirección web válida.");

        using (var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            if (!response.IsSuccessStatusCode) throw Refused(uri, response);
            if (response.Content.Headers.ContentLength > MaxPageBytes)
                throw new InvalidOperationException("La página es demasiado grande.");

            var html = ArticleMedia.FixLazyImages(await ReadBoundedHtmlAsync(response.Content, ct).ConfigureAwait(false));
            var article = new Reader(url, html).GetArticle();
            if (!article.IsReadable || string.IsNullOrWhiteSpace(article.Content))
            {
                var fallback = TryExtractSemanticContent(html, url, article);
                if (fallback is not null) return fallback;
                throw new InvalidOperationException("No se pudo extraer el artículo de la página (puede requerir inicio de sesión o JavaScript).");
            }

            return new FetchedArticle
            {
                Title = article.Title,
                Author = article.Byline ?? article.Author,
                Published = article.PublicationDate,
                SiteName = article.SiteName,
                Html = Sanitize(WithMedia(article.Content, url, article.FeaturedImage, article.Title), url),
            };
        }
    }

    /// <summary>
    /// Some sites (sciencenews.org) answer every program with Cloudflare's «Just a moment…» check, which only a browser with a person passes: it is said as it is, with the way out,
    /// and not worked around.
    /// </summary>
    static HttpRequestException Refused(Uri uri, HttpResponseMessage response)
    {
        var code = (int)response.StatusCode;
        const string WayOut = " Ábrela en el navegador y guárdala como PDF en el Inbox.";
        var message = response.Headers.TryGetValues("cf-mitigated", out var values) && values.Contains("challenge")
            ? uri.Host + " solo deja entrar a navegadores: antes de dar la página hace una comprobación (Cloudflare) que Scrinium no puede pasar (error " + code + ")." + WayOut
            : code is 401 or 403 ? uri.Host + " no deja descargar esta página (error " + code + ")." + WayOut
            : uri.Host + " respondió con el error " + code + " al pedir la página.";
        return new HttpRequestException(message, null, response.StatusCode);
    }

    /// <summary>The article with its videos as links and the page's lead image on top (see <see cref="ArticleMedia"/>), ready to sanitize.</summary>
    static string WithMedia(string content, string url, string leadImage, string title) =>
        ArticleMedia.AddLeadImage(ArticleMedia.ReplaceVideos(content, url), leadImage, title);

    private static FetchedArticle? TryExtractSemanticContent(string html, string url, SmartReader.Article parsedArticle)
    {
        var document = new HtmlParser().ParseDocument(html);
        var videos = ArticleMedia.ReplaceVideos(document.Body?.InnerHtml ?? "", url);
        if (document.Body != null) document.Body.InnerHtml = videos;
        foreach (var element in document.QuerySelectorAll("script,style,noscript,template,iframe,object,svg,canvas,nav,footer,header,form"))
            element.Remove();

        var candidate = new[]
        {
            document.QuerySelector("article"),
            document.QuerySelector("main"),
            document.Body,
        }.FirstOrDefault(element => HasReadableText(element));
        if (candidate is null) return null;

        var title = FirstNonEmpty(parsedArticle.Title, document.Title,
            document.QuerySelector("h1")?.TextContent, new Uri(url).Host);
        var author = FirstNonEmpty(parsedArticle.Byline, parsedArticle.Author,
            document.QuerySelector("meta[name='author']")?.GetAttribute("content"));
        var siteName = FirstNonEmpty(parsedArticle.SiteName,
            document.QuerySelector("meta[property='og:site_name']")?.GetAttribute("content"), new Uri(url).Host);

        return new FetchedArticle
        {
            Title = title,
            Author = author,
            Published = parsedArticle.PublicationDate,
            SiteName = siteName,
            Html = Sanitize(ArticleMedia.AddLeadImage(candidate.InnerHtml, parsedArticle.FeaturedImage ?? document.QuerySelector("meta[property='og:image']")?.GetAttribute("content"), title), url),
        };
    }

    private static bool HasReadableText(IElement? element)
    {
        if (element is null) return false;
        var text = Regex.Replace(element.TextContent ?? string.Empty, @"\s+", " ").Trim();
        return text.Length >= 40;
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private static async Task<string> ReadBoundedHtmlAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var encoding = Encoding.UTF8;
        var charset = content.Headers.ContentType?.CharSet?.Trim('"', '\'');
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try { encoding = Encoding.GetEncoding(charset); }
            catch (ArgumentException) { }
        }

        await using var source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (true)
        {
            var read = await source.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaxPageBytes)
                throw new InvalidOperationException("La página es demasiado grande.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        buffer.Position = 0;
        using var reader = new StreamReader(buffer, encoding, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps the markup an article needs (text, lists, tables, images, links) and drops everything active:
    /// scripts, frames, forms, event handlers and non-http(s) URLs.
    /// </summary>
    public static string Sanitize(string html, string baseUrl)
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.AllowedTags.Remove("form");
        sanitizer.AllowedTags.Remove("input");
        sanitizer.AllowedTags.Remove("button");
        return sanitizer.Sanitize(html, baseUrl);
    }
}
