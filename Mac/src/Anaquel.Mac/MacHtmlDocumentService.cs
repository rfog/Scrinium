using Scrinium.Feeds;

namespace Anaquel.Mac;

internal static class MacHtmlDocumentService
{
    public const long MaximumSourceBytes = 2L * 1024 * 1024;

    public static string BuildSafeHtml(string path, bool allowRemoteImages = true)
        => BuildSafeHtmlWithReadPolicy(path, null, allowRemoteImages);

    /// <param name="allowRemoteImages">The images of the page (an article saved with F, a web capture…) are on the web: the preview follows
    /// «Cargar imágenes externas» of the feeds, and the PDF loads them, as Scrinium for Windows does.</param>
    internal static string BuildSafeHtmlWithReadPolicy(string path, Func<string, bool>? canReadSource, bool allowRemoteImages = true)
    {
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".html", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".htm", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Solo se pueden imprimir documentos HTML locales.");

        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("El documento HTML ya no existe.", path);
        if (info.Length > MaximumSourceBytes)
            throw new InvalidDataException("El documento HTML supera el límite de 2 MB para crear un PDF.");
        EnsureReadable(path, canReadSource);

        string source;
        EnsureReadable(path, canReadSource);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var buffer = new MemoryStream())
        {
            if (stream.Length > MaximumSourceBytes)
                throw new InvalidDataException("El documento HTML supera el límite de 2 MB para crear un PDF.");
            var chunk = new byte[64 * 1024];
            while (true)
            {
                var read = stream.Read(chunk, 0, chunk.Length);
                if (read == 0) break;
                if (buffer.Length + read > MaximumSourceBytes)
                    throw new InvalidDataException("El documento HTML supera el límite de 2 MB para crear un PDF.");
                buffer.Write(chunk, 0, read);
            }
            buffer.Position = 0;
            using var reader = new StreamReader(buffer, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            source = reader.ReadToEnd();
        }

        // Relative images and links resolve against the page's own <base> (a saved article points it at the original)
        var sanitized = FullArticleFetcher.Sanitize(source, BaseUrlOf(source));
        var entry = new FeedEntry("document-html", Path.GetFileNameWithoutExtension(path), string.Empty,
            info.LastWriteTime, string.Empty, sanitized, "Documento");
        return FeedArticleHtmlService.Build(entry,
            "body{font:11pt/1.55 -apple-system,BlinkMacSystemFont,Arial,sans-serif;color:#20242a}article{max-width:760px;margin:0 auto}p{margin:.6em 0}img{max-width:100%;max-height:240mm;object-fit:contain}",
            allowRemoteImages);
    }

    /// <summary>The http(s) address of the document's &lt;base href&gt;, or empty.</summary>
    internal static string BaseUrlOf(string source)
    {
        var match = System.Text.RegularExpressions.Regex.Match(source, "<base\\s[^>]*href\\s*=\\s*[\"']([^\"']+)[\"']",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success) return string.Empty;
        var href = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
        return Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : string.Empty;
    }

    public static string BuildPdfHtml(string path) => BuildSafeHtml(path);

    internal static string BuildPdfHtmlWithReadPolicy(string path, Func<string, bool>? canReadSource) =>
        BuildSafeHtmlWithReadPolicy(path, canReadSource, allowRemoteImages: true);

    private static void EnsureReadable(string path, Func<string, bool>? canReadSource)
    {
        if (canReadSource is not null && !canReadSource(path))
            throw new UnauthorizedAccessException($"La política cloud no autoriza leer «{Path.GetFileName(path)}».");
    }
}
