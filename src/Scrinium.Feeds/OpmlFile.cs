using System.Xml;
using System.Xml.Linq;

namespace Scrinium.Feeds;

/// <summary>A subscription of an OPML file. <see cref="Folder"/> is empty for one outside any folder.</summary>
public sealed class OpmlFeed
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public string Folder { get; set; } = "";
}

/// <summary>
/// OPML as readers exchange it. Reading keeps one level of folders: a subscription deeper down counts as being in its top folder. The file is untrusted (DTD off, size capped), and its
/// addresses may carry private tokens, so nothing here logs them.
/// </summary>
public static class OpmlFile
{
    const long MaximumCharacters = 5 * 1024 * 1024;

    public static IReadOnlyList<OpmlFeed> Read(Stream input)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        XDocument document;
        using (var reader = XmlReader.Create(input, settings)) document = XDocument.Load(reader);
        if (!string.Equals(document.Root?.Name.LocalName, "opml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El archivo no es un OPML.");

        var body = document.Root!.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "body", StringComparison.OrdinalIgnoreCase));
        var feeds = new List<OpmlFeed>();
        if (body != null)
            foreach (var outline in Outlines(body)) Collect(outline, "", feeds);
        return feeds;
    }

    static IEnumerable<XElement> Outlines(XElement parent) => parent.Elements().Where(e => string.Equals(e.Name.LocalName, "outline", StringComparison.OrdinalIgnoreCase));

    static void Collect(XElement outline, string folder, List<OpmlFeed> feeds)
    {
        var title = Attribute(outline, "title");
        if (title.Length == 0) title = Attribute(outline, "text");
        var url = Attribute(outline, "xmlUrl");
        if (url.Length > 0)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                feeds.Add(new OpmlFeed { Title = title, Url = url, HtmlUrl = Attribute(outline, "htmlUrl"), Folder = folder });
            return;
        }
        var inner = folder.Length > 0 ? folder : title;
        foreach (var child in Outlines(outline)) Collect(child, inner, feeds);
    }

    // OPML files differ in the case of their attributes (xmlUrl, xmlurl)
    static string Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    public static string Write(IEnumerable<OpmlFeed> feeds, string title)
    {
        var body = new XElement("body");
        var list = feeds.ToList();
        foreach (var feed in list.Where(f => f.Folder.Length == 0)) body.Add(Outline(feed));
        foreach (var group in list.Where(f => f.Folder.Length > 0).GroupBy(f => f.Folder, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            body.Add(new XElement("outline", new XAttribute("text", group.Key), new XAttribute("title", group.Key), group.Select(Outline)));
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("opml", new XAttribute("version", "1.0"), new XElement("head", new XElement("title", title)), body));
        using var writer = new Utf8StringWriter();
        document.Save(writer);
        return writer.ToString();
    }

    static XElement Outline(OpmlFeed feed)
    {
        var outline = new XElement("outline", new XAttribute("text", feed.Title), new XAttribute("title", feed.Title), new XAttribute("type", "rss"), new XAttribute("xmlUrl", feed.Url));
        if (feed.HtmlUrl.Length > 0) outline.Add(new XAttribute("htmlUrl", feed.HtmlUrl));
        return outline;
    }

    sealed class Utf8StringWriter : StringWriter
    {
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
    }
}
