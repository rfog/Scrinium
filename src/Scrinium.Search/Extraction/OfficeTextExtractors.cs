using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Scrinium.Search.Extraction;

internal static class ZipParts
{
    // Decompressed size of one XML part; real documents are far below this, bombs are not.
    public static long MaxPartBytes => ExtractionLimits.XmlPartBytes;

    public static XmlReader OpenXml(ZipArchiveEntry entry) => OpenXml(entry, MaxPartBytes, out _);

    public static XmlReader OpenXml(ZipArchiveEntry entry, long maximumBytes, out int bytesRead)
    {
        var bytes = TextDecoding.ReadLimited(entry.Open(), Math.Min(MaxPartBytes, maximumBytes));
        bytesRead = bytes.Length;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            CloseInput = true,
            MaxCharactersInDocument = MaxPartBytes,
        };
        return XmlReader.Create(new MemoryStream(bytes), settings);
    }
}

/// <summary>Word, Excel and PowerPoint (Office Open XML): text lives in &lt;t&gt; elements of a few known parts.</summary>
public sealed class OpenXmlTextExtractor : ITextExtractor
{
    private const int DefaultMaximumOutputCharacters = 100_000_000;
    private const long DefaultMaximumTotalPartBytes = 512L * 1024 * 1024;
    public IReadOnlyCollection<string> Extensions { get; } = new[]
    {
        ".docx", ".docm", ".dotx", ".xlsx", ".xlsm", ".xltx", ".pptx", ".pptm", ".potx", ".ppsx",
    };

    public string Extract(Stream stream, string fileName)
        => ExtractBounded(stream, fileName, DefaultMaximumOutputCharacters, DefaultMaximumTotalPartBytes, CancellationToken.None);

    /// <summary>Extracts Open XML text with aggregate decompression, output and cancellation limits.</summary>
    public string ExtractBounded(Stream stream, string fileName, int maximumOutputCharacters, long maximumTotalPartBytes, CancellationToken cancellationToken)
    {
        if (maximumOutputCharacters <= 0) throw new ArgumentOutOfRangeException(nameof(maximumOutputCharacters));
        if (maximumTotalPartBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumTotalPartBytes));
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var builder = new StringBuilder();
        long totalPartBytes = 0;

        foreach (var entry in zip.Entries.Where(e => TextPart.IsMatch(e.FullName)).OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var reader = ZipParts.OpenXml(entry, maximumTotalPartBytes - totalPartBytes, out var bytesRead);
            totalPartBytes += bytesRead;
            reader.Read();
            while (!reader.EOF)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t" && !reader.IsEmptyElement)
                {
                    // ReadElementContentAsString already advances past the element, so do not Read() again here.
                    AppendBounded(builder, reader.ReadElementContentAsString(), maximumOutputCharacters);
                    AppendBounded(builder, " ", maximumOutputCharacters);
                    continue;
                }

                if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName is "p" or "si" or "row")
                {
                    AppendBounded(builder, "\n", maximumOutputCharacters);
                }

                reader.Read();
            }

            AppendBounded(builder, "\n", maximumOutputCharacters);
        }

        return builder.ToString();
    }

    private static void AppendBounded(StringBuilder builder, string value, int maximumCharacters)
    {
        if (value.Length > maximumCharacters - builder.Length)
            throw new InvalidDataException("El texto extraído de Office supera el límite de caracteres.");
        builder.Append(value);
    }

    private static readonly Regex TextPart = new(@"^(word/(document|footnotes|endnotes|comments|header\d*|footer\d*)\.xml|xl/sharedStrings\.xml|xl/worksheets/[^/]+\.xml|ppt/(slides/slide|notesSlides/notesSlide)\d+\.xml)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
}

/// <summary>OpenDocument (LibreOffice): everything is in content.xml as plain text nodes.</summary>
public sealed class OpenDocumentTextExtractor : ITextExtractor
{
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".odt", ".ods", ".odp", ".ott", ".ots", ".otp" };

    public string Extract(Stream stream, string fileName)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry("content.xml");
        if (entry is null)
        {
            return "";
        }

        var builder = new StringBuilder();
        using var reader = ZipParts.OpenXml(entry);
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace:
                    builder.Append(reader.Value);
                    break;
                case XmlNodeType.Element when reader.LocalName is "s" or "tab":
                    builder.Append(' ');
                    break;
                case XmlNodeType.Element when reader.LocalName == "line-break":
                case XmlNodeType.EndElement when reader.LocalName is "p" or "h":
                    builder.Append('\n');
                    break;
            }
        }

        return builder.ToString();
    }
}

public sealed class EpubTextExtractor : ITextExtractor
{
    private static long MaxChapterBytes => ExtractionLimits.EpubChapterBytes;

    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".epub" };

    public string Extract(Stream stream, string fileName)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var builder = new StringBuilder();
        var chapters = GetSpineEntries(zip);
        if (chapters.Count == 0)
        {
            chapters = zip.Entries
                .Where(IsHtmlEntry)
                .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        long totalBytes = 0;
        foreach (var entry in chapters)
        {
            if (entry.Length > MaxChapterBytes || entry.Length > ExtractionLimits.ZipTotalBytes - totalBytes ||
                builder.Length >= ExtractionLimits.ZipChars) break;
            using var part = entry.Open();
            var bytes = TextDecoding.ReadLimited(part, Math.Min(MaxChapterBytes, ExtractionLimits.ZipTotalBytes - totalBytes));
            totalBytes += bytes.Length;
            var text = HtmlTextExtractor.StripTags(TextDecoding.DecodeSmart(bytes));
            var remainingChars = ExtractionLimits.ZipChars - builder.Length;
            if (text.Length > remainingChars) text = text[..remainingChars];
            builder.AppendLine(text);
        }

        return builder.ToString();
    }

    private static List<ZipArchiveEntry> GetSpineEntries(ZipArchive zip)
    {
        try
        {
            var container = zip.GetEntry("META-INF/container.xml");
            if (container is null) return new List<ZipArchiveEntry>();
            string? packagePath = null;
            using (var stream = container.Open())
            using (var reader = XmlReader.Create(stream, SafeXmlSettings()))
            {
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "rootfile")
                    {
                        packagePath = reader.GetAttribute("full-path");
                        if (!string.IsNullOrWhiteSpace(packagePath)) break;
                    }
                }
            }
            // container.xml stores a URI path, so decode it just like manifest
            // hrefs before looking up the corresponding ZIP entry.
            if (packagePath is null || !TryResolveHref(string.Empty, packagePath, out var normalizedPackagePath) ||
                !TryFindEntry(zip, normalizedPackagePath, out var package)) return new List<ZipArchiveEntry>();

            var manifest = new Dictionary<string, string>(StringComparer.Ordinal);
            var spine = new List<string>();
            using (var stream = package.Open())
            using (var reader = XmlReader.Create(stream, SafeXmlSettings()))
            {
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element) continue;
                    if (reader.LocalName == "item")
                    {
                        var id = reader.GetAttribute("id");
                        var href = reader.GetAttribute("href");
                        var mediaType = reader.GetAttribute("media-type");
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(href) &&
                            (mediaType is null || mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) ||
                             mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase)))
                            manifest[id] = href;
                    }
                    else if (reader.LocalName == "itemref")
                    {
                        var idref = reader.GetAttribute("idref");
                        if (!string.IsNullOrWhiteSpace(idref)) spine.Add(idref);
                    }
                }
            }

            var directory = package.FullName.Contains('/') ? package.FullName[..(package.FullName.LastIndexOf('/') + 1)] : "";
            var result = new List<ZipArchiveEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var idref in spine)
            {
                if (!manifest.TryGetValue(idref, out var href) || !TryResolveHref(directory, href, out var path) ||
                    !seen.Add(path) || !TryFindEntry(zip, path, out var entry) || !IsHtmlEntry(entry)) continue;
                result.Add(entry);
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or ArgumentException or UriFormatException)
        {
            return new List<ZipArchiveEntry>();
        }
    }

    private static bool IsHtmlEntry(ZipArchiveEntry entry) =>
        entry.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) ||
        entry.FullName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
        entry.FullName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);

    private static XmlReaderSettings SafeXmlSettings() => new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        MaxCharactersInDocument = ExtractionLimits.XmlPartBytes,
    };

    private static bool TryFindEntry(ZipArchive zip, string path, out ZipArchiveEntry entry)
    {
        entry = null!;
        if (!TryNormalizeZipPath(path, out var normalized)) return false;
        entry = zip.GetEntry(normalized)!;
        return entry is not null;
    }

    private static bool TryResolveHref(string baseDirectory, string href, out string path)
    {
        path = "";
        var end = href.IndexOfAny(new[] { '#', '?' });
        if (end >= 0) href = href[..end];
        try { href = Uri.UnescapeDataString(href); }
        catch (UriFormatException) { return false; }
        if (href.Length == 0 || href.StartsWith('/') || href.Contains('\\') || href.Contains(':')) return false;
        return TryNormalizeZipPath(baseDirectory + href, out path);
    }

    private static bool TryNormalizeZipPath(string path, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\')) return false;
        var segments = new List<string>();
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0) return false;
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(segment);
        }
        if (segments.Count == 0) return false;
        normalized = string.Join('/', segments);
        return true;
    }
}
