using System.Xml;
using System.Xml.Linq;
using Scrinium.Feeds;

namespace Anaquel.Mac;

internal static class OpmlFeedStore
{
    private const long MaximumDocumentCharacters = 5 * 1024 * 1024;

    public static IReadOnlyList<FeedSource> Read(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumDocumentCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        using var reader = XmlReader.Create(input, settings);
        var document = XDocument.Load(reader);
        if (!string.Equals(document.Root?.Name.LocalName, "opml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El archivo no tiene un elemento raíz OPML.");

        var feeds = new List<FeedSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var outline in document.Descendants().Where(element => string.Equals(element.Name.LocalName, "outline", StringComparison.OrdinalIgnoreCase)))
        {
            var url = Attribute(outline, "xmlUrl", "xmlurl");
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                continue;
            var normalizedUrl = uri.ToString();
            if (!seen.Add(normalizedUrl)) continue;
            var name = Attribute(outline, "title", "text");
            if (string.IsNullOrWhiteSpace(name)) name = uri.Host;
            feeds.Add(new FeedSource { Name = name.Trim(), Url = normalizedUrl });
        }
        return feeds;
    }

    public static void Write(Stream output, IEnumerable<FeedSource> feeds)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(feeds);
        var body = new XElement("body");
        foreach (var feed in feeds)
        {
            if (string.IsNullOrWhiteSpace(feed.Name) || !Uri.TryCreate(feed.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                continue;
            var name = SanitizeXmlText(feed.Name.Trim());
            if (name.Length == 0) name = uri.Host;
            body.Add(new XElement("outline",
                new XAttribute("type", "rss"),
                new XAttribute("text", name),
                new XAttribute("title", name),
                new XAttribute("xmlUrl", uri.ToString())));
        }

        var document = new XDocument(new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("opml", new XAttribute("version", "2.0"),
                new XElement("head", new XElement("title", "Scrinium feeds")), body));
        var settings = new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true, CloseOutput = false };
        using var writer = XmlWriter.Create(output, settings);
        document.Save(writer);
    }

    private static string? Attribute(XElement element, params string[] names) => element.Attributes()
        .FirstOrDefault(attribute => names.Contains(attribute.Name.LocalName, StringComparer.OrdinalIgnoreCase))?.Value;

    private static string SanitizeXmlText(string value)
    {
        var result = new System.Text.StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                result.Append(character).Append(value[++index]);
            }
            else if (XmlConvert.IsXmlChar(character)) result.Append(character);
        }
        return result.ToString();
    }
}
