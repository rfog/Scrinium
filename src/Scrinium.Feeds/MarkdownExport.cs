using System.Globalization;
using System.Net.Http;
using System.Text;

namespace Scrinium.Feeds;

/// <summary>A captured web page as a Markdown note: a small YAML header, the title and the article converted from its sanitized HTML.</summary>
#pragma warning disable CS0618 // the new ReverseMarkdown option groups are not needed for these three
public static class MarkdownExport
{
    public static string FromArticle(FetchedArticle article, string url) => Build(article, article.Html, url);

    /// <summary>
    /// The note with the article's images inside it, as DEVONthink does: each one is written in the text as a reference (<c>![texto][aq-img-1]</c>) and its
    /// data goes at the end, one line per image (<c>[aq-img-1]: data:image/jpeg;base64,…</c>), so the note does not depend on the web and still reads well
    /// as plain text. An image that cannot be downloaded, is too big or does not fit in the note's budget stays as its web address (see <see cref="MarkdownImages"/>).
    /// </summary>
    public static async Task<string> FromArticleAsync(FetchedArticle article, string url, HttpClient http, CancellationToken ct = default)
    {
        var embedded = await MarkdownImages.DownloadAsync(article.Html, url, http, ct).ConfigureAwait(false);
        var markdown = Build(article, embedded.Html, url);
        return MarkdownImages.Attach(markdown, embedded);
    }

    static string Build(FetchedArticle article, string html, string url)
    {
        var converter = new ReverseMarkdown.Converter(new ReverseMarkdown.Config
        {
            UnknownTags = ReverseMarkdown.Config.UnknownTagsOption.Bypass, // keep the text of tags it does not know
            GithubFlavored = true,
            RemoveComments = true,
            SmartHrefHandling = true,
        });
        var body = converter.Convert(html ?? "").Trim();
        var title = string.IsNullOrWhiteSpace(article.Title) ? url : OneLine(article.Title);

        var builder = new StringBuilder();
        builder.AppendLine("---");
        builder.AppendLine("titulo: \"" + title.Replace("\"", "'") + "\"");
        builder.AppendLine("url: " + url);
        if (!string.IsNullOrWhiteSpace(article.SiteName)) builder.AppendLine("fuente: " + OneLine(article.SiteName));
        if (!string.IsNullOrWhiteSpace(article.Author)) builder.AppendLine("autor: " + OneLine(article.Author));
        if (article.Published.HasValue) builder.AppendLine("publicado: " + article.Published.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        builder.AppendLine("capturado: " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine("# " + title);
        builder.AppendLine();
        // The address in the YAML header is not shown by any preview: this line is (and a PDF of the note leaves it out, its header already has it)
        if (Uri.TryCreate(url, UriKind.Absolute, out var page) && (page.Scheme == Uri.UriSchemeHttp || page.Scheme == Uri.UriSchemeHttps))
        {
            // The address on a line of its own (a hard break: two spaces), or the justified line would stretch «Fuente:» from side to side
            builder.AppendLine("Fuente:  ");
            builder.AppendLine("<" + url + ">");
            builder.AppendLine();
        }
        builder.AppendLine(body);
        return builder.ToString();
    }

    // A byline can come with the line breaks and indentation of its markup, which would break the YAML header
    static string OneLine(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
}
