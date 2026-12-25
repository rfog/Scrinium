using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using PuppeteerSharp;
using PuppeteerSharp.Media;
using Scrinium.Core;
using Scrinium.Feeds;

namespace Scrinium.Server.Reader;

/// <summary>
/// HTML to PDF with a Chromium-family browser without a window, through the same DevTools call the desktop apps use. The page is third party's, so its scripts stay off and it reaches
/// the Internet only: an image in a feed must not make the server knock on the router or the NAS.
/// </summary>
sealed class ReaderPdf : IReaderPdfRenderer
{
    readonly string _dataDir;
    readonly string _browserPath;
    static readonly TimeSpan LaunchWait = TimeSpan.FromSeconds(30);
    IBrowser _browser;
    Process _process;
    string _profile;

    public ReaderPdf(string dataDir, string browserPath)
    {
        _dataDir = dataDir;
        _browserPath = browserPath;
    }

    /// <param name="configured">«Browser» of machine.json, if any.</param>
    public static string FindBrowser(string configured)
    {
        foreach (var chosen in new[] { Environment.GetEnvironmentVariable("SCRINIUM_BROWSER"), configured })
            if (!string.IsNullOrWhiteSpace(chosen) && File.Exists(chosen)) return chosen;
        if (OperatingSystem.IsWindows())
        {
            foreach (var programs in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
                foreach (var relative in new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" })
                {
                    var path = Path.Combine(programs, relative);
                    if (File.Exists(path)) return path;
                }
            return null;
        }
        var names = new[] { "chromium", "chromium-browser", "google-chrome-stable", "google-chrome", "microsoft-edge-stable", "microsoft-edge" };
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return names.SelectMany(n => folders.Select(f => Path.Combine(f, n))).Concat(new[] { "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" }).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Starts the browser and connects to it through the file it leaves in its profile, not through its console: PuppeteerSharp's own launch does not get on with Edge on Windows. A profile of
    /// its own for each run, so nothing of a browser somebody has open is touched and a run that died leaves nothing locked.
    /// </summary>
    async Task<IBrowser> EnsureBrowserAsync(CancellationToken ct)
    {
        if (_browser != null) return _browser;
        _profile = Path.Combine(_dataDir, "temp", "browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_profile);
        var start = new ProcessStartInfo(_browserPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "--headless", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--hide-scrollbars", "--user-data-dir=" + _profile, "--remote-debugging-port=0", "about:blank" })
            start.ArgumentList.Add(argument);
        _process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo abrir el navegador.");
        // Unread pipes would stop it when they fill up
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            said.Enqueue(e.Data);
            while (said.Count > 12) said.TryDequeue(out string _);
        };
        _process.OutputDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();

        var portFile = Path.Combine(_profile, "DevToolsActivePort");
        var deadline = DateTime.UtcNow + LaunchWait;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Edge's launcher may end with 0 and leave the real browser running: only another code is a failure
            if (_process.HasExited && _process.ExitCode != 0) throw new InvalidOperationException("El navegador se cerró al abrirlo (código " + _process.ExitCode + ")." + (said.IsEmpty ? "" : " Dijo: " + string.Join(" | ", said)));
            if (DateTime.UtcNow > deadline) throw new InvalidOperationException("El navegador no responde al abrirlo." + (said.IsEmpty ? "" : " Dijo: " + string.Join(" | ", said)));
            var lines = ReadLines(portFile);
            if (lines.Length >= 2 && int.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            {
                _browser = await Puppeteer.ConnectAsync(new ConnectOptions { BrowserWSEndpoint = "ws://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + lines[1] }).ConfigureAwait(false);
                return _browser;
            }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    // The browser may be writing it at that moment
    static string[] ReadLines(string path)
    {
        try { return File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <param name="headerText">Shown in the page header (the article's address); the footer carries the creation date and «n de total».</param>
    public async Task RenderAsync(string html, string outputPath, PdfProfile profile, string headerText, CancellationToken ct)
    {
        var temp = Path.Combine(_dataDir, "temp");
        Directory.CreateDirectory(temp);
        var htmlPath = Path.Combine(temp, "render-" + Guid.NewGuid().ToString("N") + ".html");
        var staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath)), "~" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(htmlPath, html, new UTF8Encoding(false), ct).ConfigureAwait(false);
            var pageUrl = new Uri(htmlPath).AbsoluteUri;
            var browser = await EnsureBrowserAsync(ct).ConfigureAwait(false);
            await using var page = await browser.NewPageAsync().ConfigureAwait(false);
            await page.SetJavaScriptEnabledAsync(false).ConfigureAwait(false);
            await page.SetRequestInterceptionAsync(true).ConfigureAwait(false);
            page.Request += async (_, e) =>
            {
                try
                {
                    if (await AllowedAsync(e.Request.Url, pageUrl).ConfigureAwait(false)) await e.Request.ContinueAsync().ConfigureAwait(false);
                    else await e.Request.AbortAsync().ConfigureAwait(false);
                }
                catch (PuppeteerException) { /* the page went away */ }
            };
            // A slow image is no reason to lose the article: after the wait it prints with what has arrived
            try { await page.GoToAsync(pageUrl, new NavigationOptions { WaitUntil = new[] { WaitUntilNavigation.Load }, Timeout = 60_000 }).ConfigureAwait(false); }
            catch (NavigationException) { }

            var options = new PdfOptions
            {
                PrintBackground = profile.PrintBackgrounds,
                Scale = (decimal)profile.Scale,
                Width = Mm(profile.PageWidthMm),
                Height = Mm(profile.PageHeightMm),
                MarginOptions = new MarginOptions { Top = Mm(profile.MarginTopMm), Bottom = Mm(profile.MarginBottomMm), Left = Mm(profile.MarginLeftMm), Right = Mm(profile.MarginRightMm) },
            };
            if (profile.ShowHeaderFooter)
            {
                options.DisplayHeaderFooter = true;
                options.HeaderTemplate = "<div style=\"" + TemplateStyle(profile) + "\">" + WebUtility.HtmlEncode(headerText ?? "") + "</div>";
                options.FooterTemplate = FooterTemplate(profile, DateTimeOffset.Now);
            }
            await page.PdfAsync(staging, options).ConfigureAwait(false);
            File.Move(staging, outputPath); // printed apart and moved in one step: the Inbox never shows half a PDF
        }
        finally
        {
            TryDelete(htmlPath);
            TryDelete(staging);
        }
    }

    internal static async Task<bool> AllowedAsync(string url, string pageUrl)
    {
        if (url == pageUrl || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return false;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost).ConfigureAwait(false);
            return addresses.Length > 0 && !addresses.Any(SafeWeb.IsPrivate);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException) { return false; }
    }

    static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture) + "mm";

    static string FooterTemplate(PdfProfile profile, DateTimeOffset created)
    {
        var date = created.ToString("d MMMM yyyy, HH:mm", new CultureInfo("es-ES"));
        return "<div style=\"" + TemplateStyle(profile) + "display:flex;justify-content:space-between;\">" +
               "<span>Creado el " + WebUtility.HtmlEncode(date) + "</span>" +
               "<span><span class=\"pageNumber\"></span> de <span class=\"totalPages\"></span></span></div>";
    }

    // Header and footer render outside the page: nothing is inherited, and without a font size the text is invisible
    static string TemplateStyle(PdfProfile profile) =>
        "width:100%;box-sizing:border-box;font-family:'Segoe UI','DejaVu Sans',Arial,sans-serif;font-size:8px;color:#5e6b7a;" +
        "white-space:nowrap;overflow:hidden;text-overflow:ellipsis;-webkit-print-color-adjust:exact;" +
        string.Format(CultureInfo.InvariantCulture, "padding:0 {0}mm 0 {1}mm;", profile.MarginRightMm, profile.MarginLeftMm);

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser != null)
        {
            try { await _browser.CloseAsync().ConfigureAwait(false); }
            catch (Exception ex) { Scrinium.Core.Platform.PlatformServices.Log.Warn("No se pudo cerrar el navegador con normalidad", ex); } // it is killed below all the same
            _browser.Dispose();
            _browser = null;
        }
        if (_process != null)
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _process.Dispose();
            _process = null;
        }
        if (_profile != null)
        {
            // Its helpers may take a moment to let go of the folder
            for (var i = 0; i < 10 && Directory.Exists(_profile); i++)
            {
                try { Directory.Delete(_profile, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(300).ConfigureAwait(false); }
            }
            _profile = null;
        }
    }
}
