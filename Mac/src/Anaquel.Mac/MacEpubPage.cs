using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Anaquel.Mac;

/// <summary>
/// An ePub as one scrolling page for the preview (port of Anaquel 1.10.0): the chapters of the spine, in order, in a single HTML document that keeps the
/// book's own style sheets, images and fonts. The Mac's web view cannot serve a folder under a host name as WebView2 does, so the page is self-contained:
/// style sheets go inline (their <c>url()</c> rewritten) and images and fonts as <c>data:</c> addresses, read straight from the zip without unpacking it,
/// up to <see cref="MaxInlineBytes"/>; past that, images are replaced by their alternative text. The book is third-party content: scripts, frames, forms
/// and event handlers are removed and the page carries a policy that forbids scripts and anything not inside it. Links between chapters become links
/// inside the page; a contents list opens at the top.
/// </summary>
internal static class MacEpubPage
{
    private const long MaxInlineBytes = 40L * 1024 * 1024;
    private const long MaxEntryBytes = 30L * 1024 * 1024;
    private static readonly Regex Scheme = new("^[a-zA-Z][a-zA-Z0-9+.-]*:", RegexOptions.Compiled);
    private static readonly Regex CssUrl = new(@"url\(\s*(['""]?)(?<u>[^'""\)]+)\1\s*\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CssImport = new(@"@import[^;]+;", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";

    public sealed record Result(string Html, string Title, int Chapters, bool ImagesOmitted);

    public static Result Build(string epub, string fallbackTitle)
    {
        using var zip = ZipFile.OpenRead(epub);
        var entries = zip.Entries.Where(entry => entry.Name.Length > 0)
            .GroupBy(entry => entry.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        string? Text(string path) => entries.TryGetValue(path, out var entry) && entry.Length <= MaxEntryBytes
            ? new StreamReader(entry.Open(), Encoding.UTF8).ReadToEnd()
            : null;

        var container = Text("META-INF/container.xml") ?? throw new InvalidDataException("No es un ePub válido (falta META-INF/container.xml).");
        var rootfile = XDocument.Parse(container).Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
        var opfRelative = (string?)rootfile?.Attribute("full-path");
        if (string.IsNullOrEmpty(opfRelative)) throw new InvalidDataException("El ePub no indica su fichero de contenido.");
        var opfPath = Normalise("", opfRelative, out _);
        var opf = XDocument.Parse(Text(opfPath) ?? throw new InvalidDataException("No se encuentra el fichero de contenido del ePub."));
        var opfDir = opfPath.Contains('/') ? opfPath[..opfPath.LastIndexOf('/')] : "";

        var title = opf.Descendants().Where(e => e.Name.LocalName == "title").Select(e => e.Value.Trim()).FirstOrDefault(t => t.Length > 0) ?? fallbackTitle;
        var manifest = opf.Descendants(Opf + "item")
            .GroupBy(item => (string?)item.Attribute("id") ?? "")
            .ToDictionary(group => group.Key, group => (string?)group.First().Attribute("href") ?? "", StringComparer.Ordinal);
        var chapters = opf.Descendants(Opf + "itemref").Select(r => (string?)r.Attribute("idref"))
            .Where(id => id is not null && manifest.ContainsKey(id))
            .Select(id => Normalise(opfDir, manifest[id!], out _))
            .Where(entries.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (chapters.Count == 0) throw new InvalidDataException("El ePub no tiene capítulos que mostrar.");

        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < chapters.Count; i++) index[chapters[i]] = i + 1;

        long inlined = 0;
        var omitted = false;
        // An image, font or other resource of the book as a data: address, while the budget lasts
        string? DataUrl(string path)
        {
            if (!entries.TryGetValue(path, out var entry) || entry.Length > MaxEntryBytes) return null;
            if (inlined + entry.Length > MaxInlineBytes) { omitted = true; return null; }
            using var memory = new MemoryStream();
            using (var stream = entry.Open()) stream.CopyTo(memory);
            inlined += memory.Length;
            return "data:" + MimeOf(path) + ";base64," + Convert.ToBase64String(memory.ToArray());
        }
        string InlineCss(string css, string dir) => CssUrl.Replace(CssImport.Replace(css, ""), match =>
        {
            var value = match.Groups["u"].Value.Trim();
            if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return match.Value;
            if (Scheme.IsMatch(value) || value.StartsWith("//", StringComparison.Ordinal)) return "url(\"\")"; // nothing from outside the book
            return DataUrl(Normalise(dir, value, out _)) is { } data ? "url(\"" + data + "\")" : "url(\"\")";
        });

        var parser = new HtmlParser();
        var sheets = new List<string>();
        var styles = new StringBuilder();
        var body = new StringBuilder();
        var names = new List<string>();
        for (var i = 0; i < chapters.Count; i++)
        {
            var number = i + 1;
            var dir = chapters[i].Contains('/') ? chapters[i][..chapters[i].LastIndexOf('/')] : "";
            var document = parser.ParseDocument(Text(chapters[i]) ?? "");

            foreach (var link in document.QuerySelectorAll("link[rel~='stylesheet'][href]"))
            {
                var href = link.GetAttribute("href") ?? "";
                var path = Normalise(dir, href, out _);
                if (!Scheme.IsMatch(href) && !sheets.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    sheets.Add(path);
                    var sheetDir = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
                    if (Text(path) is { } css) styles.Append(InlineCss(css, sheetDir)).Append('\n');
                }
            }
            foreach (var style in document.QuerySelectorAll("head style")) styles.Append(InlineCss(style.TextContent, dir)).Append('\n');

            var content = document.Body;
            if (content is null) continue;
            foreach (var element in content.QuerySelectorAll("script, iframe, object, embed, form, base, link, meta, style").ToList()) element.Remove();
            foreach (var element in content.QuerySelectorAll("*").ToList())
            {
                foreach (var attribute in element.Attributes.Where(a => a.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase)).ToList()) element.RemoveAttribute(attribute.Name);
                if (element.GetAttribute("style") is { } inline) element.SetAttribute("style", InlineCss(inline, dir));
                var id = element.GetAttribute("id");
                if (!string.IsNullOrEmpty(id)) element.SetAttribute("id", "c" + number + "-" + id);
                foreach (var attribute in new[] { "src", "poster" }) Embed(element, attribute, dir);
                if (element.LocalName is "image" or "use") { Embed(element, "href", dir); Embed(element, "xlink:href", dir); }
                if (element.LocalName == "a") RewriteLink(element, dir, index, number);
            }

            var name = document.QuerySelector("title")?.TextContent?.Trim();
            if (string.IsNullOrEmpty(name)) name = content.QuerySelector("h1, h2, h3")?.TextContent?.Trim();
            if (string.IsNullOrEmpty(name)) name = "Capítulo " + number;
            names.Add(Regex.Replace(name, @"\s+", " "));
            body.Append("<section id=\"aq-ch-").Append(number).Append("\" class=\"aq-chapter\">").Append(content.InnerHtml).Append("</section>\n");
        }

        void Embed(IElement element, string attribute, string dir)
        {
            var value = element.GetAttribute(attribute);
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("#", StringComparison.Ordinal)) return;
            if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;
            if (Scheme.IsMatch(value) || value.StartsWith("//", StringComparison.Ordinal)) { element.RemoveAttribute(attribute); return; }
            if (DataUrl(Normalise(dir, value, out _)) is { } data) element.SetAttribute(attribute, data);
            else element.RemoveAttribute(attribute);
        }

        var page = new StringBuilder();
        page.Append("<!doctype html><meta charset=\"utf-8\">")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:; media-src data:\">")
            .Append("<title>").Append(WebUtility.HtmlEncode(title)).Append("</title>");
        if (styles.Length > 0) page.Append("<style>").Append(styles.ToString().Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase)).Append("</style>");
        // Defaults of the reader go last: a book that styles <body> keeps its fonts and colours, but cannot overflow the pane
        page.Append("<style>:root{color-scheme:light}html{background:#fff}body{max-width:46em;margin-left:auto!important;margin-right:auto!important;padding:0 22px 40px;box-sizing:border-box;overflow-wrap:break-word}")
            .Append("img,svg,video{max-width:100%;height:auto}.aq-chapter{margin-top:2.2em;padding-top:1.2em;border-top:1px solid #8884;scroll-margin-top:40px}")
            .Append(".aq-bar{position:sticky;top:0;z-index:5;background:#fff;border-bottom:1px solid #8886;padding:7px 22px;margin:0 -22px 14px;font:600 13px -apple-system,sans-serif;color:#555}")
            .Append(Scrinium.Feeds.MarkdownView.ContentsCss).Append(".aq-toc ol{list-style:decimal inside}</style>")
            // The list is in the fixed bar, so it can be opened wherever the reading is (Anaquel 2.1.0)
            .Append("<body><div class=\"aq-bar aq-head\"><span class=\"aq-name\">").Append(WebUtility.HtmlEncode(title)).Append("</span>")
            .Append("<details class=\"aq-toc\"><summary>Contenido (").Append(chapters.Count).Append(")</summary><ol>");
        for (var i = 0; i < names.Count; i++)
            page.Append("<li><a target=\"_self\" href=\"#aq-ch-").Append(i + 1).Append("\">").Append(WebUtility.HtmlEncode(names[i])).Append("</a></li>");
        page.Append("</ol></details></div>\n").Append(body).Append("</body>");
        return new Result(page.ToString(), title, chapters.Count, omitted);
    }

    /// <summary>Joins a relative address to the folder of the chapter and resolves «.» and «..»; the result is a path from the root of the book with «/».</summary>
    private static string Normalise(string baseDir, string href, out string? fragment)
    {
        fragment = null;
        var h = href ?? "";
        var hash = h.IndexOf('#');
        if (hash >= 0) { fragment = h[(hash + 1)..]; h = h[..hash]; }
        var query = h.IndexOf('?');
        if (query >= 0) h = h[..query];
        try { h = Uri.UnescapeDataString(h); } catch (UriFormatException) { }
        var parts = new List<string>();
        foreach (var segment in ((baseDir ?? "") + "/" + h.Replace('\\', '/')).Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else parts.Add(segment);
        }
        return string.Join("/", parts);
    }

    private static void RewriteLink(IElement anchor, string dir, Dictionary<string, int> index, int number)
    {
        var href = anchor.GetAttribute("href");
        if (string.IsNullOrWhiteSpace(href)) return;
        if (href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) { anchor.RemoveAttribute("href"); return; }
        if (Scheme.IsMatch(href)) return; // http(s) and mailto open outside the preview
        var fragment = href.IndexOf('#') >= 0 ? href[(href.IndexOf('#') + 1)..] : null;
        if (href.StartsWith("#", StringComparison.Ordinal))
        {
            // A link inside its own chapter: the ids of every chapter carry its number as a prefix
            anchor.SetAttribute("href", string.IsNullOrEmpty(fragment) ? "#aq-ch-" + number : "#c" + number + "-" + fragment);
            anchor.SetAttribute("target", "_self");
            return;
        }
        if (index.TryGetValue(Normalise(dir, href, out _), out var chapter))
        {
            anchor.SetAttribute("href", string.IsNullOrEmpty(fragment) ? "#aq-ch-" + chapter : "#c" + chapter + "-" + fragment);
            anchor.SetAttribute("target", "_self");
        }
        else anchor.RemoveAttribute("href");
    }

    private static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".svg" => "image/svg+xml", ".webp" => "image/webp",
        ".ttf" => "font/ttf", ".otf" => "font/otf", ".woff" => "font/woff", ".woff2" => "font/woff2", ".mp3" => "audio/mpeg", ".mp4" => "video/mp4",
        ".css" => "text/css", _ => "application/octet-stream",
    };
}
