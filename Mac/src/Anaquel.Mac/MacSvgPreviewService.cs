using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Anaquel.Mac;

/// <summary>Removes active and external SVG content before ImageIO rasterizes a preview.</summary>
internal static class MacSvgPreviewService
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XLinkNamespace = "http://www.w3.org/1999/xlink";
    public const long MaximumSourceBytes = 30L * 1024 * 1024;
    private const long MaximumDocumentCharacters = 30L * 1024 * 1024;
    private const int MaximumElementCount = 100_000;
    private const int MaximumDepth = 128;

    private static readonly HashSet<string> AllowedElements = new(StringComparer.Ordinal)
    {
        "svg", "g", "a", "defs", "symbol", "use", "title", "desc",
        "rect", "circle", "ellipse", "line", "polyline", "polygon", "path",
        "text", "tspan", "textPath", "switch",
        "linearGradient", "radialGradient", "stop", "pattern", "marker", "clipPath", "mask",
        "filter", "feBlend", "feColorMatrix", "feComponentTransfer", "feComposite", "feConvolveMatrix",
        "feDiffuseLighting", "feDisplacementMap", "feDistantLight", "feDropShadow", "feFlood", "feFuncA",
        "feFuncB", "feFuncG", "feFuncR", "feGaussianBlur", "feImage", "feMerge", "feMergeNode",
        "feMorphology", "feOffset", "fePointLight", "feSpecularLighting", "feSpotLight", "feTile", "feTurbulence",
        "image", "style"
    };

    private static readonly HashSet<string> LocalReferenceAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "fill", "stroke", "filter", "clip-path", "mask", "marker-start", "marker-mid", "marker-end"
    };

    private static readonly Regex UrlFunction = new(@"url\s*\(\s*(['""]?)(.*?)\1\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SafeLocalUrl = new(@"^\s*url\(\s*['""]?#[-_A-Za-z0-9:.]+['""]?\s*\)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UnsafeCss = new(@"@import|expression\s*\(|javascript\s*:|vbscript\s*:|behavior\s*:|-moz-binding",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CssComment = new(@"/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    public static bool SupportsPath(string path) => Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase);

    public static string Sanitize(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Encoding.UTF8.GetByteCount(source) > MaximumSourceBytes)
            throw new InvalidDataException("El SVG supera el límite de 30 MB.");
        using var preflight = XmlReader.Create(new StringReader(source), Settings());
        ValidateComplexity(preflight, CancellationToken.None);
        using var input = new StringReader(source);
        using var reader = XmlReader.Create(input, Settings());
        var document = XDocument.Load(reader, LoadOptions.None);
        return SanitizeDocument(document);
    }

    public static string CreateSanitizedCopy(string path, string temporaryDirectory, CancellationToken cancellationToken,
        Func<string, bool>? canReadSource)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureReadable(path, canReadSource);
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("El SVG ya no existe.", path);
        if (info.Length > MaximumSourceBytes) throw new InvalidDataException("El SVG supera el límite de 30 MB.");

        XDocument document;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length > MaximumSourceBytes) throw new InvalidDataException("El SVG supera el límite de 30 MB.");
            using (var preflight = XmlReader.Create(stream, Settings())) ValidateComplexity(preflight, cancellationToken);
            stream.Position = 0;
            using var reader = XmlReader.Create(stream, Settings());
            document = XDocument.Load(reader, LoadOptions.None);
        }
        cancellationToken.ThrowIfCancellationRequested();
        EnsureReadable(path, canReadSource);
        var sanitized = SanitizeDocument(document, cancellationToken);
        var directory = Path.GetFullPath(temporaryDirectory);
        Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, "svg-preview-" + Guid.NewGuid().ToString("N") + ".svg");
        try
        {
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = XmlWriter.Create(stream, new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                OmitXmlDeclaration = true,
                Indent = false,
                CloseOutput = false,
            });
            using var textReader = XmlReader.Create(new StringReader(sanitized), Settings());
            XDocument.Load(textReader).Save(writer);
            writer.Flush();
            cancellationToken.ThrowIfCancellationRequested();
            return output;
        }
        catch
        {
            TryDelete(output);
            throw;
        }
    }

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaximumDocumentCharacters,
        MaxCharactersFromEntities = 0,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = false,
    };

    private static void ValidateComplexity(XmlReader reader, CancellationToken cancellationToken)
    {
        var elements = 0;
        while (reader.Read())
        {
            if ((elements & 0x3ff) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (reader.Depth > MaximumDepth) throw new InvalidDataException("El SVG supera el límite de anidamiento.");
            if (reader.NodeType == XmlNodeType.Element && ++elements > MaximumElementCount)
                throw new InvalidDataException("El SVG contiene demasiados elementos.");
        }
    }

    private static string SanitizeDocument(XDocument document, CancellationToken cancellationToken = default)
    {
        var root = document.Root;
        if (root is null || root.Name != XName.Get("svg", SvgNamespace))
            throw new InvalidDataException("El documento no contiene una raíz SVG válida.");

        foreach (var element in root.DescendantsAndSelf().ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.Name.NamespaceName != SvgNamespace || !AllowedElements.Contains(element.Name.LocalName))
            {
                element.Remove();
                continue;
            }

            foreach (var attribute in element.Attributes().ToArray())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                if (attribute.Name.Namespace == XNamespace.Xml && attribute.Name.LocalName is "lang" or "space") continue;
                if (attribute.Name.NamespaceName.Length > 0 &&
                    !(attribute.Name.NamespaceName == XLinkNamespace && attribute.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase)))
                {
                    attribute.Remove();
                    continue;
                }

                var name = attribute.Name.LocalName;
                var value = CssComment.Replace(attribute.Value, " ").Trim();
                if (!string.Equals(value, attribute.Value.Trim(), StringComparison.Ordinal)) attribute.Value = value;
                if (value.Contains('\\'))
                {
                    attribute.Remove();
                    continue;
                }
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name.Equals("src", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("base", StringComparison.OrdinalIgnoreCase) || ContainsUnsafeProtocol(value))
                {
                    attribute.Remove();
                    continue;
                }

                if (name.Equals("href", StringComparison.OrdinalIgnoreCase))
                {
                    if (!value.StartsWith('#') || value.Length < 2 || value.Any(char.IsControl)) attribute.Remove();
                    continue;
                }

                if (name.Equals("style", StringComparison.OrdinalIgnoreCase))
                {
                    if (ContainsUnsafeUrl(value) || UnsafeCss.IsMatch(value) || ContainsUnsafeProtocol(value)) attribute.Remove();
                    continue;
                }

                if (UrlFunction.IsMatch(value))
                {
                    if (!LocalReferenceAttributes.Contains(name) || ContainsUnsafeUrl(value)) attribute.Remove();
                    continue;
                }
                if (UnsafeCss.IsMatch(value)) attribute.Remove();
            }

            if (element.Name.LocalName == "style")
            {
                var css = CssComment.Replace(element.Value, " ");
                if (css.Contains('\\') || ContainsUnsafeUrl(css) || UnsafeCss.IsMatch(css) || ContainsUnsafeProtocol(css)) element.Remove();
                else element.Value = css;
            }
        }

        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static bool ContainsUnsafeProtocol(string value) =>
        value.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("vbscript:", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("file:", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("http:", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("https:", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("ftp:", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("data:", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsUnsafeUrl(string value) => UrlFunction.Matches(value)
        .Cast<Match>()
        .Any(match => !SafeLocalUrl.IsMatch(match.Value));

    private static void EnsureReadable(string path, Func<string, bool>? canReadSource)
    {
        if (canReadSource is not null && !canReadSource(path))
            throw new UnauthorizedAccessException($"La política cloud no autoriza leer «{Path.GetFileName(path)}».");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
