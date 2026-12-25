using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Anaquel.Mac;

/// <summary>Read-only text preview for XLSX and PPTX packages. Macros, links, embedded objects and media are ignored.</summary>
internal static class OpenXmlPreviewService
{
    private const long MaxArchiveBytes = 32 * 1024 * 1024;
    private const long MaxExpandedBytes = 128 * 1024 * 1024;
    private const int MaxXmlCharacters = 20 * 1024 * 1024;
    private const int MaxItems = 100_000;
    private const int MaxHtmlCharacters = 32 * 1024 * 1024;
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Presentation = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private sealed record PackagePart(ZipArchiveEntry Entry, string Name);

    public static async Task<string> ConvertToSafeHtmlAsync(string path, CancellationToken cancellationToken)
        => await ConvertToSafeHtmlWithReadPolicyAsync(path, cancellationToken, null).ConfigureAwait(false);

    internal static async Task<string> ConvertToSafeHtmlWithReadPolicyAsync(string path, CancellationToken cancellationToken,
        Func<string, bool>? canReadSource)
    {
        var fullPath = Path.GetFullPath(path);
        var extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("La vista Open XML solo admite .xlsx y .pptx.");
        var info = new FileInfo(fullPath);
        if (!info.Exists) throw new FileNotFoundException("No se encuentra el documento.", fullPath);
        if (info.Length > MaxArchiveBytes) throw new InvalidDataException("El documento supera 32 MB.");
        EnsureReadable(fullPath, canReadSource);

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureReadable(fullPath, canReadSource);
            using var archive = ZipFile.OpenRead(fullPath);
            long expandedBytes = 0;
            foreach (var entry in archive.Entries)
            {
                expandedBytes = checked(expandedBytes + entry.Length);
                if (expandedBytes > MaxExpandedBytes) throw new InvalidDataException("El contenido descomprimido supera 128 MB.");
            }
            var body = extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
                ? BuildWorkbook(archive, cancellationToken)
                : BuildPresentation(archive, cancellationToken);
            return WrapHtml(body);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureReadable(string path, Func<string, bool>? canReadSource)
    {
        if (canReadSource is not null && !canReadSource(path))
            throw new UnauthorizedAccessException($"La política cloud no autoriza leer «{Path.GetFileName(path)}».");
    }

    private static string BuildWorkbook(ZipArchive archive, CancellationToken ct)
    {
        var shared = archive.GetEntry("xl/sharedStrings.xml") is { } sharedEntry
            ? ReadXml(sharedEntry).Root?.Elements(Spreadsheet + "si").Select(si => string.Concat(si.Descendants(Spreadsheet + "t").Select(t => t.Value))).ToArray()
                ?? Array.Empty<string>()
            : Array.Empty<string>();
        var workbookEntry = archive.GetEntry("xl/workbook.xml");
        var sheets = workbookEntry is null
            ? FindPackageParts(archive, "xl/worksheets/", "sheet")
            : OrderPackageParts(archive, "xl/workbook.xml", "xl/_rels/workbook.xml.rels",
                ReadXml(workbookEntry).Root?.Element(Spreadsheet + "sheets")?.Elements(Spreadsheet + "sheet") ?? Enumerable.Empty<XElement>(),
                "xl/worksheets/", "sheet", "worksheet");
        if (sheets.Length == 0) throw new InvalidDataException("El XLSX no contiene hojas legibles.");
        var html = new StringBuilder("<h1>Vista de hoja de cálculo</h1>");
        var count = 0;
        foreach (var sheet in sheets)
        {
            ct.ThrowIfCancellationRequested();
            if (++count > MaxItems) throw new InvalidDataException("El libro supera el límite de 100.000 hojas y celdas.");
            AppendBounded(html, "<h2>"); AppendBounded(html, E(sheet.Name)); AppendBounded(html, "</h2><table><tbody>");
            var root = ReadXml(sheet.Entry).Root;
            foreach (var row in root?.Element(Spreadsheet + "sheetData")?.Elements(Spreadsheet + "row") ?? Enumerable.Empty<XElement>())
            {
                AppendBounded(html, "<tr>");
                foreach (var cell in row.Elements(Spreadsheet + "c"))
                {
                    if (++count > MaxItems) throw new InvalidDataException("La hoja supera el límite de 100.000 celdas.");
                    var value = cell.Element(Spreadsheet + "v")?.Value ?? string.Concat(cell.Descendants(Spreadsheet + "t").Select(t => t.Value));
                    if ((string?)cell.Attribute("t") == "s" && int.TryParse(value, out var index) && index >= 0 && index < shared.Length) value = shared[index];
                    AppendBounded(html, "<td data-cell=\""); AppendBounded(html, E((string?)cell.Attribute("r") ?? ""));
                    AppendBounded(html, "\">"); AppendBounded(html, E(value)); AppendBounded(html, "</td>");
                }
                AppendBounded(html, "</tr>");
            }
            AppendBounded(html, "</tbody></table>");
        }
        return html.ToString();
    }

    private static string BuildPresentation(ZipArchive archive, CancellationToken ct)
    {
        var presentationEntry = archive.GetEntry("ppt/presentation.xml");
        var slides = presentationEntry is null
            ? FindPackageParts(archive, "ppt/slides/", "slide")
            : OrderPackageParts(archive, "ppt/presentation.xml", "ppt/_rels/presentation.xml.rels",
                ReadXml(presentationEntry).Root?.Element(Presentation + "sldIdLst")?.Elements(Presentation + "sldId") ?? Enumerable.Empty<XElement>(),
                "ppt/slides/", "slide", "slide");
        if (slides.Length == 0) throw new InvalidDataException("El PPTX no contiene diapositivas legibles.");
        var html = new StringBuilder("<h1>Vista de presentación</h1>");
        var count = 0;
        for (var index = 0; index < slides.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            if (++count > MaxItems) throw new InvalidDataException("La presentación supera el límite de 100.000 diapositivas y bloques de texto.");
            var slide = slides[index];
            AppendBounded(html, "<section><h2>Diapositiva "); AppendBounded(html, (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)); AppendBounded(html, "</h2>");
            foreach (var paragraph in ReadXml(slide.Entry).Descendants(Drawing + "p"))
            {
                var text = string.Concat(paragraph.Descendants(Drawing + "t").Select(t => t.Value));
                if (text.Length == 0) continue;
                if (++count > MaxItems) throw new InvalidDataException("La presentación supera el límite de 100.000 diapositivas y bloques de texto.");
                AppendBounded(html, "<p>"); AppendBounded(html, E(text)); AppendBounded(html, "</p>");
            }
            AppendBounded(html, "</section>");
        }
        return html.ToString();
    }

    private static PackagePart[] FindPackageParts(ZipArchive archive, string directory, string filePrefix) => archive.Entries
        .Where(entry => IsDirectPackagePart(entry.FullName, directory, filePrefix))
        .OrderBy(entry => NaturalIndex(Path.GetFileNameWithoutExtension(entry.FullName)))
        .ThenBy(entry => entry.FullName, StringComparer.Ordinal)
        .Select(entry => new PackagePart(entry, Path.GetFileNameWithoutExtension(entry.FullName)))
        .ToArray();

    private static PackagePart[] OrderPackageParts(ZipArchive archive, string parentPart, string relationshipsPart,
        IEnumerable<XElement> items, string expectedDirectory, string expectedFilePrefix, string relationshipKind)
    {
        var relationshipsEntry = archive.GetEntry(relationshipsPart);
        if (relationshipsEntry is null) return FindPackageParts(archive, expectedDirectory, expectedFilePrefix);
        var relationships = ReadXml(relationshipsEntry).Root?.Elements(PackageRelationships + "Relationship")
            .Where(element => ((string?)element.Attribute("Type"))?.EndsWith("/" + relationshipKind, StringComparison.Ordinal) == true &&
                              !string.Equals((string?)element.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase))
            .Select(element => (Id: (string?)element.Attribute("Id"), Target: ResolvePackageTarget(parentPart, (string?)element.Attribute("Target"))))
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Id) && pair.Target is not null)
            .GroupBy(pair => pair.Id!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Target!, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = new List<PackagePart>();
        var usedTargets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var id = (string?)item.Attribute(OfficeRelationships + "id");
            if (id is null || !relationships.TryGetValue(id, out var target) ||
                !IsDirectPackagePart(target, expectedDirectory, expectedFilePrefix) ||
                !usedTargets.Add(target)) continue;
            if (archive.GetEntry(target) is not { } entry) continue;
            var fallbackName = Path.GetFileNameWithoutExtension(target);
            var displayName = (string?)item.Attribute("name");
            parts.Add(new PackagePart(entry, string.IsNullOrWhiteSpace(displayName) ? fallbackName : displayName));
        }
        return parts.ToArray();
    }

    private static string? ResolvePackageTarget(string parentPart, string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var colon = target.IndexOf(':');
        var slash = target.IndexOfAny(new[] { '/', '\\' });
        if (colon >= 0 && (slash < 0 || colon < slash)) return null;
        var decoded = Uri.UnescapeDataString(target.Replace('\\', '/'));
        var segments = new List<string>();
        var combined = decoded.StartsWith("/", StringComparison.Ordinal)
            ? decoded.TrimStart('/')
            : Path.GetDirectoryName(parentPart)!.Replace('\\', '/') + "/" + decoded;
        foreach (var segment in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0) return null;
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        return segments.Count == 0 ? null : string.Join('/', segments);
    }

    private static bool IsDirectPackagePart(string path, string expectedDirectory, string expectedFilePrefix) =>
        string.Equals(Path.GetDirectoryName(path)?.Replace('\\', '/'), expectedDirectory.TrimEnd('/'), StringComparison.Ordinal) &&
        Path.GetFileName(path).StartsWith(expectedFilePrefix, StringComparison.Ordinal) &&
        Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase);

    private static void AppendBounded(StringBuilder builder, string value)
    {
        if (builder.Length + value.Length > MaxHtmlCharacters)
            throw new InvalidDataException("La vista del documento supera el límite de 32 MB.");
        builder.Append(value);
    }

    private static XDocument ReadXml(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxXmlCharacters) throw new InvalidDataException("Una parte XML supera 20 MB.");
        using var input = entry.Open();
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxXmlCharacters,
            IgnoreComments = true,
        });
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static int NaturalIndex(string name)
    {
        var digits = new string(name.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
        return int.TryParse(digits, out var value) ? value : int.MaxValue;
    }

    private static string E(string value) => WebUtility.HtmlEncode(value);

    private static string WrapHtml(string body) => "<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\"><style>body{font:15px/1.5 -apple-system,BlinkMacSystemFont,sans-serif;color:#222;margin:0 auto;padding:28px;max-width:1000px}table{border-collapse:collapse;width:100%;margin:12px 0 28px}td{border:1px solid #d6d6d6;padding:5px 8px;white-space:pre-wrap;overflow-wrap:anywhere}tr:nth-child(even){background:#f6f7f8}section{border:1px solid #ddd;border-radius:10px;margin:16px 0;padding:14px 20px;min-height:100px}section h2{color:#666}p{white-space:pre-wrap}</style></head><body>" + body + "</body></html>";
}
