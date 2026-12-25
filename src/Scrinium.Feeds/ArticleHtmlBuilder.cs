using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Scrinium.Feeds;

public static class ArticleHtmlBuilder
{
    // Scripts are disabled in the renderer, so native lazy-loading would leave below-the-fold images blank in the PDF.
    static readonly Regex LazyLoading = new Regex(@"\sloading\s*=\s*[""']?lazy[""']?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Content-Security-Policy for showing third-party feed HTML on screen: no script, images and styles only.</summary>
    public const string PreviewPolicy = "default-src 'none'; img-src * data: blob:; style-src 'unsafe-inline'; font-src *; media-src *";

    // A wide formula scrolls on its own on a phone, instead of widening the page
    const string MathCss = "\nmath[display=\"block\"]{margin:.8em 0;max-width:100%;overflow-x:auto}";

    /// <param name="contentSecurityPolicy">Optional policy added as a meta tag (the on-screen preview uses it; printing does not need it).</param>
    public static string Build(FeedEntry entry, string css, string contentSecurityPolicy = null)
    {
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html>");
        html.AppendLine("<html lang=\"es\"><head><meta charset=\"utf-8\">");
        if (!string.IsNullOrEmpty(contentSecurityPolicy))
            html.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(WebUtility.HtmlEncode(contentSecurityPolicy)).AppendLine("\">");
        if (!string.IsNullOrEmpty(entry.Link))
        {
            // Feed content often uses relative image URLs; <base> makes them resolve against the original article.
            html.Append("<base href=\"").Append(WebUtility.HtmlEncode(entry.Link)).AppendLine("\">");
        }

        html.Append("<title>").Append(WebUtility.HtmlEncode(entry.Title)).AppendLine("</title>");
        html.Append("<style>").Append(css).Append(MathCss).AppendLine("</style>");
        html.AppendLine("</head><body><article>");
        html.AppendLine("<header class=\"dp-header\">");
        html.Append("<h1 class=\"dp-title\">").Append(WebUtility.HtmlEncode(entry.Title)).AppendLine("</h1>");
        html.Append("<p class=\"dp-meta\">").Append(WebUtility.HtmlEncode(BuildMeta(entry))).AppendLine("</p>");
        if (!string.IsNullOrEmpty(entry.Link))
        {
            var link = WebUtility.HtmlEncode(entry.Link);
            html.Append("<p class=\"dp-link\"><a href=\"").Append(link).Append("\">").Append(link).AppendLine("</a></p>");
        }

        html.AppendLine("</header>");
        html.AppendLine("<div class=\"dp-content\">");
        html.AppendLine(TexMath.Render(LazyLoading.Replace(entry.ContentHtml, "")));
        html.AppendLine("</div></article></body></html>");
        return html.ToString();
    }

    public static string SuggestFileName(FeedEntry entry)
    {
        var date = (entry.Published ?? DateTimeOffset.Now).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // The date goes last because at the start it hid the title in the file lists; the title is cut here so FileNames.Sanitize never cuts the date off
        const int maxTitle = 95;
        var title = (entry.Title ?? "").Trim();
        if (title.Length > maxTitle) title = title.Substring(0, char.IsHighSurrogate(title[maxTitle - 1]) ? maxTitle - 1 : maxTitle).TrimEnd();
        return title.Length == 0 ? date : title + " - " + date;
    }

    static string BuildMeta(FeedEntry entry)
    {
        var parts = new List<string> { entry.SourceName };
        if (!string.IsNullOrWhiteSpace(entry.Author)) parts.Add(entry.Author);
        if (entry.Published.HasValue)
        {
            // A note's YAML header gives a day, not a time: midnight on the dot would read as a time it never had
            var local = entry.Published.Value.ToLocalTime();
            parts.Add(local.ToString(local.TimeOfDay == TimeSpan.Zero ? "d MMMM yyyy" : "d MMMM yyyy, HH:mm", new CultureInfo("es-ES")));
        }
        return string.Join(" | ", parts);
    }
}
