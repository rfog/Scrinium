using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Anaquel.Mac;

/// <summary>
/// Serves the pdf.js viewer of Anaquel for Windows and the open PDFs from 127.0.0.1 (only this Mac reaches it). Windows does the same with WebView2's
/// resource interception; WebKit has no such hook for http, and pdf.js needs its viewer and the document on the same http origin (file:// breaks its
/// modules and its worker). The document is read on each request, with ranges, so a big PDF is not loaded whole; it is never held open between requests,
/// so Synology Drive and the save can replace it. The viewer page gets Anaquel's scripts (settings, page, marks, save) as same-origin script files,
/// which its own policy accepts; inline scripts and styles it refuses.
/// </summary>
internal sealed class MacPdfJsServer
{
    private sealed class Document
    {
        public required string Path { get; init; }
        public required bool Annotate { get; init; }
        public required string SettingsScript { get; init; }
        public required Func<string, string, Task<bool>> Save { get; init; }
        public string Marks = "[]";
    }

    private static readonly Lazy<MacPdfJsServer> Shared = new(() => new MacPdfJsServer());
    private static readonly Regex TokenInFile = new(@"/doc/([0-9a-f]{32})\.pdf", RegexOptions.Compiled);
    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".mjs"] = "text/javascript",
        [".js"] = "text/javascript",
        [".css"] = "text/css",
        [".json"] = "application/json",
        [".ftl"] = "text/plain; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".wasm"] = "application/wasm",
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
        [".pfb"] = "application/octet-stream",
        [".bcmap"] = "application/octet-stream",
        [".icc"] = "application/octet-stream",
    };

    private readonly HttpListener _listener = new();
    private readonly string _root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "pdfjs")) + Path.DirectorySeparatorChar;
    private readonly ConcurrentDictionary<string, Document> _documents = new();

    public static MacPdfJsServer Instance => Shared.Value;

    public int Port { get; }
    public string Origin => "http://127.0.0.1:" + Port;
    public bool IsAvailable => File.Exists(Path.Combine(_root, "web", "viewer.html"));

    private MacPdfJsServer()
    {
        // A free port of the loopback: asked to the system, then given to the listener
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _listener.Prefixes.Add(Origin + "/");
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
        MacAppLog.Info("Visor PDF: servidor local en " + Origin);
    }

    /// <summary>Makes a PDF reachable by the viewer; the token goes in its address and names it in the messages and the save.</summary>
    /// <param name="save">Receives the path of the saved copy and the underline/strike-out marks as JSON; true when the original was replaced.</param>
    public string Register(string path, bool annotate, string? settingsScript, Func<string, string, Task<bool>> save)
    {
        var token = Guid.NewGuid().ToString("N");
        _documents[token] = new Document { Path = path, Annotate = annotate, SettingsScript = settingsScript ?? "", Save = save };
        return token;
    }

    public void Unregister(string? token)
    {
        if (token is not null) _documents.TryRemove(token, out _);
    }

    /// <param name="page">Page to open at (pdf.js reads it from the fragment); 0 or 1 = the first.</param>
    public string ViewerUrl(string token, int page = 0, string? search = null)
    {
        // The «v» makes pdf.js fetch the file again after a save in place
        var file = Uri.EscapeDataString("/doc/" + token + ".pdf?v=" + Guid.NewGuid().ToString("N"));
        var url = Origin + "/pdfjs/web/viewer.html?file=" + file;
        var fragment = new List<string>();
        if (page > 1) fragment.Add("page=" + page);
        if (!string.IsNullOrWhiteSpace(search)) fragment.Add("search=" + Uri.EscapeDataString(search));
        return fragment.Count == 0 ? url : url + "#" + string.Join("&", fragment);
    }

    public bool IsViewerAddress(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && uri.Port == Port;

    private async Task AcceptLoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            var request = context.Request;
            var path = Uri.UnescapeDataString(request.Url!.AbsolutePath);
            response.Headers["Cache-Control"] = "no-store";
            if (request.HttpMethod == "POST" && path.StartsWith("/aq/save/", StringComparison.Ordinal))
                await ReceiveSaveAsync(request, response, path["/aq/save/".Length..]);
            else if (path.StartsWith("/doc/", StringComparison.Ordinal) && path.EndsWith(".pdf", StringComparison.Ordinal))
                await SendDocumentAsync(request, response, path["/doc/".Length..^".pdf".Length]);
            else if (path == "/aq/settings.js")
                await SendTextAsync(response, Find(request.QueryString["t"])?.SettingsScript ?? "", "text/javascript");
            else if (path.StartsWith("/aq/", StringComparison.Ordinal) && MacPdfJsScripts.Get(path["/aq/".Length..]) is { } script)
                await SendTextAsync(response, script, "text/javascript");
            else if (path == "/pdfjs/web/viewer.html")
                await SendViewerAsync(request, response);
            else if (path.StartsWith("/pdfjs/", StringComparison.Ordinal))
                await SendAssetAsync(response, path["/pdfjs/".Length..]);
            else NotFound(response);
        }
        catch (Exception ex) when (ex is IOException or HttpListenerException or UnauthorizedAccessException)
        {
            MacAppLog.Warn("Visor PDF: " + ex.Message);
            TryStatus(response, 500);
        }
        catch (Exception ex)
        {
            MacAppLog.Error("Visor PDF: " + ex);
            TryStatus(response, 500);
        }
        finally
        {
            try { response.Close(); } catch { }
        }
    }

    private Document? Find(string? token) => token is not null && _documents.TryGetValue(token, out var document) ? document : null;

    /// <summary>viewer.html with Anaquel's scripts before pdf.js (classic scripts run before its module): settings, then the scripts of the mode.</summary>
    private async Task SendViewerAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var file = request.QueryString["file"] ?? "";
        var token = TokenInFile.Match(file) is { Success: true } match ? match.Groups[1].Value : null;
        var document = Find(token);
        if (document is null) { NotFound(response); return; }
        var html = await File.ReadAllTextAsync(Path.Combine(_root, "web", "viewer.html"));
        var scripts = new StringBuilder();
        scripts.Append("<link rel=\"stylesheet\" href=\"/pdfjs/web/anaquel.css\" />");
        scripts.Append("<script src=\"/aq/settings.js?t=").Append(token).Append("\"></script>");
        scripts.Append("<script src=\"/aq/common.js\"></script>");
        scripts.Append("<script src=\"/pdfjs/web/scrinium-colors.js\"></script>"); // the colours of the pages, the same file as the web and Windows
        if (document.Annotate)
        {
            scripts.Append("<script src=\"/aq/highlight.js\"></script>");
            scripts.Append("<script src=\"/aq/marks.js\"></script>");
            scripts.Append("<script src=\"/pdfjs/web/scrinium-select.js\"></script>"); // select the text, then tap a colour (the same file as the web)
            scripts.Append("<script src=\"/aq/save.js\"></script>");
        }
        else scripts.Append("<script src=\"/aq/preview.js\"></script>");
        const string anchor = "<script src=\"../build/pdf.mjs\" type=\"module\"></script>";
        html = html.Contains(anchor, StringComparison.Ordinal) ? html.Replace(anchor, scripts + anchor) : html.Replace("</head>", scripts + "</head>");
        await SendTextAsync(response, html, "text/html; charset=utf-8");
    }

    private async Task SendAssetAsync(HttpListenerResponse response, string relative)
    {
        var candidate = Path.GetFullPath(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar)));
        // Nothing outside the viewer's folder: the page is local, but it renders PDF content of third parties
        if (!candidate.StartsWith(_root, StringComparison.Ordinal) || !File.Exists(candidate)) { NotFound(response); return; }
        response.ContentType = MimeTypes.TryGetValue(Path.GetExtension(candidate), out var known) ? known : "application/octet-stream";
        var bytes = await File.ReadAllBytesAsync(candidate);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    /// <summary>The PDF, whole or by ranges (pdf.js asks for ranges when the server offers them, and shows the first pages before the rest arrives).</summary>
    private async Task SendDocumentAsync(HttpListenerRequest request, HttpListenerResponse response, string token)
    {
        var document = Find(token);
        if (document is null || !File.Exists(document.Path)) { NotFound(response); return; }
        await using var stream = new FileStream(document.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        var length = stream.Length;
        long start = 0, end = length - 1;
        var range = request.Headers["Range"];
        if (range is not null && Regex.Match(range, @"^bytes=(\d*)-(\d*)$") is { Success: true } parts)
        {
            if (parts.Groups[1].Value.Length > 0)
            {
                start = long.Parse(parts.Groups[1].Value);
                if (parts.Groups[2].Value.Length > 0) end = Math.Min(long.Parse(parts.Groups[2].Value), length - 1);
            }
            else if (parts.Groups[2].Value.Length > 0) start = Math.Max(0, length - long.Parse(parts.Groups[2].Value));
            if (start > end || start >= length)
            {
                response.StatusCode = 416;
                response.Headers["Content-Range"] = "bytes */" + length;
                return;
            }
            response.StatusCode = 206;
            response.Headers["Content-Range"] = $"bytes {start}-{end}/{length}";
        }
        response.ContentType = "application/pdf";
        response.Headers["Accept-Ranges"] = "bytes";
        response.ContentLength64 = end - start + 1;
        stream.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[81920];
        var left = end - start + 1;
        while (left > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)));
            if (read == 0) break;
            await response.OutputStream.WriteAsync(buffer.AsMemory(0, read));
            left -= read;
        }
    }

    /// <summary>The save of the annotator: first its underline/strike-out marks (JSON), then the PDF that pdf.js produced, written to a temporary file.</summary>
    private async Task ReceiveSaveAsync(HttpListenerRequest request, HttpListenerResponse response, string token)
    {
        var document = Find(token);
        if (document is null || !document.Annotate) { NotFound(response); return; }
        if (request.QueryString["part"] == "marks")
        {
            using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
            document.Marks = await reader.ReadToEndAsync();
            response.StatusCode = 204;
            return;
        }
        var folder = Path.Combine(Path.GetTempPath(), "ScriniumMac-pdf");
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, "annot-" + Guid.NewGuid().ToString("N") + ".pdf");
        await using (var target = File.Create(temporary)) await request.InputStream.CopyToAsync(target);
        var marks = document.Marks;
        document.Marks = "[]";
        bool saved;
        try { saved = await document.Save(temporary, marks); }
        finally { try { File.Delete(temporary); } catch (IOException) { } }
        response.StatusCode = saved ? 200 : 500;
    }

    private static async Task SendTextAsync(HttpListenerResponse response, string text, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        response.ContentType = contentType;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    private static void NotFound(HttpListenerResponse response) => TryStatus(response, 404);

    private static void TryStatus(HttpListenerResponse response, int status)
    {
        try { response.StatusCode = status; } catch { }
    }
}
