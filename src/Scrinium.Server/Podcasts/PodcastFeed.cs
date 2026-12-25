using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Scrinium.Server.Podcasts;

/// <summary>A podcast's feed: its own data and its episodes with audio (an item without an enclosure is not an episode).</summary>
sealed class ParsedPodcast
{
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Image { get; set; } = "";
    public string Link { get; set; } = "";
    public List<FeedEpisode> Episodes { get; } = new();
}

/// <summary>Reads RSS 2.0 with the iTunes extensions, which is what podcasts publish. No DTD, no external entities.</summary>
static class PodcastFeed
{
    static readonly XNamespace Itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";
    static readonly XNamespace Content = "http://purl.org/rss/1.0/modules/content/";
    const long MaximumCharacters = 50L * 1024 * 1024;

    public static ParsedPodcast Parse(Stream input)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaximumCharacters, IgnoreComments = true };
        XDocument document;
        using (var reader = XmlReader.Create(input, settings)) document = XDocument.Load(reader);
        var channel = document.Root?.Name.LocalName == "rss" ? document.Root.Element("channel") : null;
        if (channel == null) throw new InvalidDataException("No es el feed de un podcast (RSS).");

        var podcast = new ParsedPodcast
        {
            Title = Text(channel.Element("title")),
            Author = Text(channel.Element(Itunes + "author")),
            Image = HttpUrl((string)channel.Element(Itunes + "image")?.Attribute("href")) ?? HttpUrl(Text(channel.Element("image")?.Element("url"))) ?? "",
            Link = HttpUrl(Text(channel.Element("link"))) ?? "",
        };
        foreach (var item in channel.Elements("item"))
        {
            var enclosure = item.Elements("enclosure").FirstOrDefault(e => HttpUrl((string)e.Attribute("url")) != null);
            if (enclosure == null) continue;
            var audio = HttpUrl((string)enclosure.Attribute("url"));
            var guid = Text(item.Element("guid"));
            podcast.Episodes.Add(new FeedEpisode
            {
                Guid = guid.Length > 0 ? guid : audio,
                Title = Text(item.Element("title")),
                Description = PlainText(Text(item.Element(Content + "encoded")) is { Length: > 0 } encoded ? encoded : Text(item.Element("description")) is { Length: > 0 } d ? d : Text(item.Element(Itunes + "summary"))),
                AudioUrl = audio,
                AudioType = (string)enclosure.Attribute("type") ?? "",
                Duration = Duration(Text(item.Element(Itunes + "duration"))),
                Published = Date(Text(item.Element("pubDate")))?.ToUnixTimeMilliseconds(),
                Image = HttpUrl((string)item.Element(Itunes + "image")?.Attribute("href")) ?? "",
                Link = HttpUrl(Text(item.Element("link"))) ?? "",
            });
        }
        return podcast;
    }

    static string Text(XElement element) => element?.Value.Trim() ?? "";

    static string HttpUrl(string value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri.AbsoluteUri : null;

    /// <summary>«3600», «1:02:03» or «62:03», in seconds; 0 when it cannot be read.</summary>
    internal static double Duration(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        var parts = value.Trim().Split(':');
        double seconds = 0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || n < 0) return 0;
            seconds = seconds * 60 + n;
        }
        return parts.Length <= 3 ? seconds : 0;
    }

    internal static DateTimeOffset? Date(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = raw.Trim();
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)) return parsed;
        // RFC 822: «Tue, 05 Nov 2026 10:00:00 GMT» or «+0100», with or without the day of the week
        value = Regex.Replace(value, @"^[A-Za-z]{3},\s*", "");
        value = Regex.Replace(value, @"\s+(GMT|UTC|UT|Z)$", " +0000", RegexOptions.IgnoreCase);
        value = Regex.Replace(value, @"\s+(EST|EDT|CST|CDT|MST|MDT|PST|PDT)$", m => " " + (m.Groups[1].Value.ToUpperInvariant() switch
        {
            "EST" => "-0500", "EDT" => "-0400", "CST" => "-0600", "CDT" => "-0500", "MST" => "-0700", "MDT" => "-0600", "PST" => "-0800", _ => "-0700",
        }));
        foreach (var format in new[] { "d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm zzz", "d MMM yyyy HH:mm:ss", "d MMM yy HH:mm:ss zzz" })
        {
            var withColon = Regex.Replace(value, @"([+-]\d{2})(\d{2})$", "$1:$2");
            if (DateTimeOffset.TryParseExact(withColon, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out parsed)) return parsed;
        }
        return null;
    }

    /// <summary>The episode notes as text, in paragraphs: they come from a third party and are shown as text, never as markup.</summary>
    internal static string PlainText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var text = Regex.Replace(html, @"<\s*(br|/p|/div|/li|/h\d)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<\s*li\b[^>]*>", "• ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]*>", "");
        text = System.Net.WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"[ \t ]+", " ");
        text = Regex.Replace(text, @" *\n *", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        return text.Length > 20000 ? text.Substring(0, 20000) + "…" : text;
    }
}
