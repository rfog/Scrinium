using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Scrinium.Feeds;

/// <summary>
/// Hand-rolled RSS 1.0/2.0 / Atom parser. System.ServiceModel.Syndication rejects many real-world feeds
/// (non-RFC822 dates, missing elements), and Inoreader output only needs a small subset anyway.
/// </summary>
public sealed class FeedReader
{
    internal const int MaxFeedBytes = 8 * 1024 * 1024;
    static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    static readonly XNamespace Rss1 = "http://purl.org/rss/1.0/";
    static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    static readonly XNamespace ContentNs = "http://purl.org/rss/1.0/modules/content/";
    static readonly XNamespace DublinCore = "http://purl.org/dc/elements/1.1/";
    static readonly XNamespace Media = "http://search.yahoo.com/mrss/";

    static readonly string[] Rfc822Formats =
    {
        "ddd, d MMM yyyy HH:mm:ss zzz",
        "ddd, d MMM yyyy HH:mm zzz",
        "d MMM yyyy HH:mm:ss zzz",
        "d MMM yyyy HH:mm zzz",
    };

    static readonly Regex NumericOffset = new Regex(@"([+-]\d{2})(\d{2})$", RegexOptions.Compiled);

    readonly HttpClient _http;

    public FeedReader(HttpClient http) { _http = http; }

    public async Task<IReadOnlyList<FeedEntry>> ReadAsync(string url, string sourceName, CancellationToken ct = default)
    {
        using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length > MaxFeedBytes)
                throw new InvalidDataException($"El feed supera el límite de {MaxFeedBytes / (1024 * 1024)} MiB.");
            using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                // The parser works on a seekable copy: XmlReader may need to re-read the prolog to sniff the encoding
                var buffer = new MemoryStream();
                var chunk = new byte[81920];
                while (true)
                {
                    var read = await stream.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false);
                    if (read == 0) break;
                    if (buffer.Length + read > MaxFeedBytes)
                        throw new InvalidDataException($"El feed supera el límite de {MaxFeedBytes / (1024 * 1024)} MiB.");
                    await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                buffer.Position = 0;
                var entries = Parse(buffer, sourceName);
                var canonicalUrl = Uri.TryCreate(url, UriKind.Absolute, out var feedUri)
                    ? new UriBuilder(feedUri) { Fragment = string.Empty }.Uri.AbsoluteUri
                    : url;
                var sourceKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalUrl)))[..20].ToLowerInvariant();
                return entries.Select(entry => entry.WithScopedId($"feed:{sourceKey}:{entry.Id}")).ToArray();
            }
        }
    }

    /// <summary>
    /// One polite reading of a feed: sends what the last reading left (<paramref name="etag"/>, <paramref name="lastModified"/>) and says when nothing changed or the site asks to wait,
    /// which are answers and not failures. Ids stay as the feed gives them. Throws on a real failure (HttpRequestException, InvalidDataException, XmlException, a timeout).
    /// </summary>
    public async Task<FeedFetch> FetchAsync(string url, string sourceName, string etag, string lastModified, CancellationToken ct = default)
    {
        using var response = await SendFollowingAsync(url, etag, lastModified, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotModified) return new FeedFetch { NotModified = true, ETag = etag, LastModified = lastModified };
        if (response.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable)
        {
            var wait = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
            return new FeedFetch { Throttled = true, RetryAfter = wait, ETag = etag, LastModified = lastModified };
        }
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length > MaxFeedBytes)
            throw new InvalidDataException($"El feed supera el límite de {MaxFeedBytes / (1024 * 1024)} MiB.");
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaxFeedBytes) throw new InvalidDataException($"El feed supera el límite de {MaxFeedBytes / (1024 * 1024)} MiB.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        buffer.Position = 0;
        var parsed = ParseDocument(buffer, sourceName);
        return new FeedFetch
        {
            Title = parsed.Title, Entries = parsed.Entries,
            ETag = response.Headers.ETag?.ToString(), LastModified = response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>HttpClient does not follow a redirect from https to http, and old blogs still send one: a feed is public text, so it is followed here, a few hops at most.</summary>
    async Task<HttpResponseMessage> SendFollowingAsync(string url, string etag, string lastModified, CancellationToken ct)
    {
        var address = new Uri(url);
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (!string.IsNullOrEmpty(etag)) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            if (!string.IsNullOrEmpty(lastModified)) request.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var next = response.Headers.Location;
            if (status is < 300 or >= 400 || status == 304 || next == null || hop >= 4) return response;
            response.Dispose();
            address = next.IsAbsoluteUri ? next : new Uri(address, next);
            if (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("El feed redirige a una dirección que no es web.");
        }
    }

    public static IReadOnlyList<FeedEntry> Parse(Stream stream, string sourceName) => ParseDocument(stream, sourceName).Entries;

    /// <summary>The feed's own title and its entries. A document that is not well-formed gets a second chance once repaired (see <see cref="RepairXml"/>): real feeds carry stray ampersands and HTML entities.</summary>
    public static ParsedFeed ParseDocument(Stream stream, string sourceName)
    {
        var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        XDocument document;
        try { document = LoadXml(new MemoryStream(bytes.ToArray())); }
        catch (XmlException) { document = LoadXml(new MemoryStream(Encoding.UTF8.GetBytes(RepairXml(bytes.ToArray())))); }
        var root = document.Root ?? throw new InvalidDataException("Documento de feed vacío.");
        var isAtom = root.Name == Atom + "feed";
        var title = Clean(isAtom ? root.Element(Atom + "title")?.Value
            : root.Descendants().FirstOrDefault(e => e.Name.LocalName == "channel")?.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value);
        return new ParsedFeed(title, isAtom ? ParseAtom(root, sourceName) : ParseRss(root, sourceName));
    }

    static XDocument LoadXml(Stream stream)
    {
        // DTD processing stays off: feeds are untrusted input and entity expansion is a known DoS vector.
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersInDocument = MaxFeedBytes,
            MaxCharactersFromEntities = 0,
            CheckCharacters = false,
        };
        using (var reader = XmlReader.Create(stream, settings))
            return XDocument.Load(reader);
    }

    static readonly Regex DeclaredEncoding = new Regex(@"^\s*<\?xml[^>]*encoding\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex XmlDeclaration = new Regex(@"^\s*<\?xml[^>]*\?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex DoctypeDeclaration = new Regex(@"<!DOCTYPE[^>\[]*(\[[^\]]*\])?[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex StrayAmpersand = new Regex(@"&(?!(?:amp|lt|gt|quot|apos|#\d+|#[xX][0-9a-fA-F]+);)", RegexOptions.Compiled);
    static readonly Regex NamedEntity = new Regex(@"&([a-zA-Z][a-zA-Z0-9]{1,31});", RegexOptions.Compiled);
    static readonly Regex ForbiddenCharacters = new Regex(@"[\x00-\x08\x0B\x0C\x0E-\x1F]", RegexOptions.Compiled);

    /// <summary>
    /// The usual faults that a tolerant reader forgives and an XML parser does not: text before the prolog, HTML entities (&amp;nbsp;), bare ampersands in addresses and control characters.
    /// </summary>
    internal static string RepairXml(byte[] bytes)
    {
        var text = DecodeXml(bytes);
        var start = text.IndexOf('<');
        if (start > 0) text = text.Substring(start);
        text = XmlDeclaration.Replace(text, "");
        text = DoctypeDeclaration.Replace(text, "");
        text = ForbiddenCharacters.Replace(text, "");
        text = NamedEntity.Replace(text, match =>
        {
            var name = match.Groups[1].Value;
            if (name is "amp" or "lt" or "gt" or "quot" or "apos") return match.Value;
            var decoded = System.Net.WebUtility.HtmlDecode(match.Value);
            return decoded == match.Value ? "&amp;" + name + ";" : "&#" + char.ConvertToUtf32(decoded, 0).ToString(CultureInfo.InvariantCulture) + ";";
        });
        return StrayAmpersand.Replace(text, "&amp;");
    }

    static string DecodeXml(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        var declared = DeclaredEncoding.Match(text);
        if (!declared.Success || declared.Groups[1].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) return text;
        try { return Encoding.GetEncoding(declared.Groups[1].Value).GetString(bytes); }
        catch (ArgumentException) { return text; }
    }

    static List<FeedEntry> ParseRss(XElement root, string sourceName)
    {
        var entries = new List<FeedEntry>();
        var items = root.Descendants().Where(item => item.Name.LocalName == "item" &&
            (item.Name.Namespace == XNamespace.None || item.Name.Namespace == Rss1));
        foreach (var item in items)
        {
            string? Value(string name) => item.Elements().FirstOrDefault(element => element.Name.LocalName == name &&
                (element.Name.Namespace == item.Name.Namespace || element.Name.Namespace == XNamespace.None))?.Value;
            var title = Clean(Value("title")) ?? "(sin título)";
            var link = Clean(Value("link"));
            var published = ParseDate(Value("pubDate") ?? item.Element(DublinCore + "date")?.Value);
            var author = Clean(item.Element(DublinCore + "creator")?.Value ?? Value("author"));

            // content:encoded carries the full article; description is often a truncated teaser.
            var content = item.Element(ContentNs + "encoded")?.Value ?? Value("description") ?? "";
            if (string.IsNullOrWhiteSpace(content)) content = MediaContent(item);
            var id = Clean(Value("guid")) ?? Clean((string?)item.Attribute(Rdf + "about")) ?? link ?? SyntheticId(title, published);

            entries.Add(new FeedEntry(id, title, link, published, author, content, sourceName));
        }

        return entries;
    }

    static List<FeedEntry> ParseAtom(XElement root, string sourceName)
    {
        var entries = new List<FeedEntry>();
        foreach (var entry in root.Elements(Atom + "entry"))
        {
            var title = Clean(entry.Element(Atom + "title")?.Value) ?? "(sin título)";
            var link = entry.Elements(Atom + "link")
                .FirstOrDefault(l => { var rel = (string)l.Attribute("rel"); return rel == null || rel == "alternate"; })
                ?.Attribute("href")?.Value;
            var published = ParseDate(entry.Element(Atom + "published")?.Value ?? entry.Element(Atom + "updated")?.Value);
            var author = Clean(entry.Element(Atom + "author")?.Element(Atom + "name")?.Value);
            var content = AtomContent(entry.Element(Atom + "content")) ?? AtomContent(entry.Element(Atom + "summary")) ?? "";
            if (string.IsNullOrWhiteSpace(content)) content = MediaContent(entry);
            var id = Clean(entry.Element(Atom + "id")?.Value) ?? link ?? SyntheticId(title, published);

            entries.Add(new FeedEntry(id, title, link, published, author, content, sourceName));
        }

        return entries;
    }

    /// <summary>What a video feed (YouTube) brings instead of an article: its picture and description, as HTML. Empty when there is neither.</summary>
    static string MediaContent(XElement item)
    {
        var media = item.Descendants().Where(e => e.Name.Namespace == Media).ToList();
        var picture = media.FirstOrDefault(e => e.Name.LocalName == "thumbnail")?.Attribute("url")?.Value;
        var description = media.FirstOrDefault(e => e.Name.LocalName == "description")?.Value;
        var html = new StringBuilder();
        if (Uri.TryCreate(picture, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            html.Append("<p><img src=\"").Append(System.Net.WebUtility.HtmlEncode(picture)).Append("\" alt=\"\"></p>");
        if (!string.IsNullOrWhiteSpace(description))
            foreach (var paragraph in description.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                html.Append("<p>").Append(System.Net.WebUtility.HtmlEncode(paragraph)).Append("</p>");
        return html.ToString();
    }

    static string? AtomContent(XElement? element)
    {
        if (element is null) return null;
        if (string.Equals((string?)element.Attribute("type"), "xhtml", StringComparison.OrdinalIgnoreCase))
        {
            var markup = string.Concat(element.Elements().Select(child => child.ToString(SaveOptions.DisableFormatting)));
            if (!string.IsNullOrWhiteSpace(markup)) return markup;
        }
        return element.Value;
    }

    internal static DateTimeOffset? ParseDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var value = raw.Trim();
        if (value.IndexOf(',') < 0 && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var iso))
            return iso;

        // RFC 822 zones come as "+0000", "GMT" or "UT"; the zzz specifier only understands "+00:00".
        value = Regex.Replace(value, @" (GMT|UTC|UT|Z)$", " +00:00", RegexOptions.IgnoreCase);
        value = NumericOffset.Replace(value, "$1:$2");

        if (DateTimeOffset.TryParseExact(value, Rfc822Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var rfc))
            return rfc;

        // Real feeds get the weekday wrong ("Fri, 01 Oct 2026" was a Thursday) and .NET refuses the date: without it, the day, month and year say enough
        var withoutWeekday = Regex.Replace(value, @"^[A-Za-z]{3,9},\s*", "");
        if (withoutWeekday.Length != value.Length && DateTimeOffset.TryParse(withoutWeekday, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var corrected))
            return corrected;

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var fallback) ? fallback : (DateTimeOffset?)null;
    }

    static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // Items without guid or link still need a stable key, otherwise they reappear as unread on every refresh.
    static string SyntheticId(string title, DateTimeOffset? published)
    {
        using (var sha = SHA256.Create())
        {
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(title + "|" + published?.ToString("O")));
            return "sha256:" + BitConverter.ToString(bytes, 0, 16).Replace("-", "");
        }
    }
}
