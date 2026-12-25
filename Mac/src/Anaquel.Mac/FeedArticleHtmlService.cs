using AngleSharp.Html.Parser;
using Scrinium.Feeds;

namespace Anaquel.Mac;

internal static class FeedArticleHtmlService
{
    private const int MaximumHtmlCharacters = 2 * 1024 * 1024;

    public static string Build(FeedEntry entry, string css, bool allowRemoteImages)
    {
        var articleUri = TryHttpUri(entry.Link);
        var safeLink = articleUri?.AbsoluteUri ?? string.Empty;
        var content = entry.ContentHtml ?? string.Empty;
        var wasTruncated = content.Length > MaximumHtmlCharacters;
        if (wasTruncated) content = content[..MaximumHtmlCharacters];
        if (string.IsNullOrWhiteSpace(content))
            content = "<p>Este feed no incluye el cuerpo del artículo. Usa «Descargar artículo completo» para obtenerlo.</p>";
        var safeEntry = entry.WithLink(safeLink).WithContent(FullArticleFetcher.Sanitize(content, safeLink));
        var document = new HtmlParser().ParseDocument(safeEntry.ContentHtml);
        if (wasTruncated && document.Body is { } body)
        {
            var notice = document.CreateElement("p");
            notice.TextContent = "La vista previa está limitada a los primeros 2 MiB del artículo.";
            body.AppendChild(notice);
        }
        foreach (var image in document.QuerySelectorAll("img").Skip(100)) image.Remove();
        foreach (var anchor in document.QuerySelectorAll("a"))
        {
            var href = anchor.GetAttribute("href");
            var target = articleUri is null || string.IsNullOrWhiteSpace(href) ? null : TryHttpUri(href, articleUri);
            if (target is null) anchor.RemoveAttribute("href");
            else anchor.SetAttribute("href", target.AbsoluteUri);
            anchor.RemoveAttribute("target");
            anchor.RemoveAttribute("ping");
        }
        safeEntry = safeEntry.WithContent(document.Body?.InnerHtml ?? safeEntry.ContentHtml);
        if (css.Length > 256 * 1024) css = css[..(256 * 1024)];
        // White page as in Anaquel for Windows (WebView2 paints one): WebKit leaves it transparent over the dark app, and the article styles write
        // dark text for printing. First, so a style sheet of the user's can still change it.
        css = ":root{color-scheme:light}html{background:#fff}\n" + css;
        var imageSources = allowRemoteImages ? "https: http:" : string.Empty;
        var policy = $"default-src 'none'; img-src data: blob: {imageSources}; style-src 'unsafe-inline'; font-src data:; media-src 'none'; connect-src 'none'; frame-src 'none'; object-src 'none'; form-action 'none'; base-uri https: http:";
        var html = ArticleHtmlBuilder.Build(safeEntry, css, policy);
        document = new HtmlParser().ParseDocument(html);
        return document.DocumentElement?.OuterHtml ?? html;
    }

    private static Uri? TryHttpUri(string? value, Uri? baseUri = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var valid = baseUri is null
            ? Uri.TryCreate(value, UriKind.Absolute, out var absolute) ? absolute : null
            : Uri.TryCreate(baseUri, value, out var resolved) ? resolved : null;
        return valid?.Scheme is "http" or "https" ? valid : null;
    }
}
