using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Anaquel
{
    /// <summary>
    /// Serves the bundled pdf.js viewer and the current document from a fake https origin via WebResourceRequested.
    /// pdf.js refuses to open a file from a different origin than the viewer, and file:// breaks its ES modules
    /// and worker, so both must come from the same synthetic host.
    /// </summary>
    internal sealed class LocalContentServer
    {
        // Not a .local name: with one, WebView2 holds every page for two seconds before it starts parsing (measured: 2030 ms against 25 ms until domInteractive, whatever the PDF's size)
        public const string Origin = "https://scrinium.example";
        public const string DocumentPath = "/doc/current.pdf";

        static readonly Dictionary<string, string> MimeTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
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
        };

        readonly CoreWebView2Environment _environment;
        readonly string _pdfJsRoot;
        byte[] _document;

        public LocalContentServer(CoreWebView2Environment environment, string pdfJsRoot)
        {
            _environment = environment;
            _pdfJsRoot = Path.GetFullPath(pdfJsRoot) + Path.DirectorySeparatorChar;
        }

        /// <summary>The document is held in memory so the original file stays unlocked for sync clients and for saving.</summary>
        public void SetDocument(byte[] content) => _document = content;

        /// <summary>Only where annotating is allowed: the viewer also gets the common «select the text, then tap a colour» script.</summary>
        public bool Annotating { get; set; }

        public void Attach(CoreWebView2 core)
        {
            core.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
        }

        /// <param name="page">Page to open at (pdf.js reads it from the address fragment); 0 = the first.</param>
        /// <param name="token">Goes in the file address so the page can tell which document reports (the page-position messages carry it back).</param>
        public static string BuildViewerUrl(string searchText, int page = 0, string token = null)
        {
            // The cache-busting token forces pdf.js to refetch after an in-place save
            var file = Uri.EscapeDataString(DocumentPath + "?v=" + (token ?? Guid.NewGuid().ToString("N")));
            var url = Origin + "/pdfjs/web/viewer.html?file=" + file;
            var fragment = new List<string>();
            if (page > 1) fragment.Add("page=" + page);
            if (!string.IsNullOrWhiteSpace(searchText)) fragment.Add("search=" + Uri.EscapeDataString(searchText));
            return fragment.Count == 0 ? url : url + "#" + string.Join("&", fragment);
        }

        void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var uri = new Uri(e.Request.Uri);
            var path = Uri.UnescapeDataString(uri.AbsolutePath);

            if (path.Equals(DocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                e.Response = _document == null ? NotFound() : Ok(_document, "application/pdf");
                return;
            }

            const string prefix = "/pdfjs/";
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var candidate = Path.GetFullPath(Path.Combine(_pdfJsRoot, path.Substring(prefix.Length).Replace('/', Path.DirectorySeparatorChar)));

                // Reject traversal outside the viewer folder: the page is local but still renders untrusted PDF content
                if (candidate.StartsWith(_pdfJsRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                {
                    var mime = MimeTypes.TryGetValue(Path.GetExtension(candidate), out var known) ? known : "application/octet-stream";
                    var content = File.ReadAllBytes(candidate);
                    if (path.Equals("/pdfjs/web/viewer.html", StringComparison.OrdinalIgnoreCase)) content = WithScripts(content, Annotating);
                    e.Response = Ok(content, mime);
                    return;
                }
            }

            e.Response = NotFound();
        }

        // Before the viewer's modules, as the web and the Mac do: the script must hear «webviewerloaded»
        // The colours of the pages (dark, inverted for scans) in every viewer, the same file as the web and the Mac; selecting to annotate only when annotating
        static byte[] WithScripts(byte[] viewerHtml, bool annotating)
        {
            var html = System.Text.Encoding.UTF8.GetString(viewerHtml);
            var at = html.IndexOf("<script src=\"../build/pdf.mjs\"", StringComparison.Ordinal);
            var scripts = (annotating ? "<script src=\"/pdfjs/web/scrinium-select.js\"></script>\n" : "") + "<script src=\"/pdfjs/web/scrinium-colors.js\"></script>\n";
            return at < 0 ? viewerHtml : System.Text.Encoding.UTF8.GetBytes(html.Insert(at, scripts));
        }

        CoreWebView2WebResourceResponse Ok(byte[] content, string mime) =>
            _environment.CreateWebResourceResponse(new MemoryStream(content, false), 200, "OK", "Content-Type: " + mime + "\r\nCache-Control: no-store");

        CoreWebView2WebResourceResponse NotFound() =>
            _environment.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
    }
}
