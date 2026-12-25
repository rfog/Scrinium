using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Scrinium.Search;

namespace Anaquel.Mac;

/// <summary>
/// The pdf.js viewer of Anaquel for Windows (PdfViewerControl) in WebKit: read only for the preview, or with pdf.js' editors (highlight, text, drawing)
/// and Anaquel's underline and strike-out for the annotator. A save writes the PDF that pdf.js produced over the original in one step, adds the
/// underlines and strike-outs as real annotations, and reloads the viewer at the same page.
/// </summary>
internal sealed class MacPdfJsView : ContentControl
{
    private const string UnsavedScript =
        "(() => { const app = window.PDFViewerApplication; if (!app || !app.pdfDocument) return false;" +
        " app.pdfViewer?._layerProperties?.annotationEditorUIManager?.endCurrentEditing();" +
        " return !!(app._annotationStorageModified || app.pdfThumbnailViewer?.hasStructuralChanges?.() || (window.__aqMarks && window.__aqMarks.length > 0)); })()";

    private readonly NativeWebView _browser = new();
    private readonly bool _annotate;
    private readonly Func<MacPdfAnnotationSettings>? _settings;
    private string? _token;
    private string? _pendingUrl;
    private TaskCompletionSource<bool>? _saveCompletion;
    private bool _reloadAfterSave = true;
    private bool _blanking;

    public MacPdfJsView(bool annotate, Func<MacPdfAnnotationSettings>? settings = null)
    {
        _annotate = annotate;
        _settings = settings;
        Content = _browser;
        _browser.AdapterCreated += (_, _) => Dispatcher.UIThread.Post(NavigatePending);
        _browser.WebMessageReceived += (_, args) =>
        {
            var message = args.Body;
            Dispatcher.UIThread.Post(() => OnMessage(message));
        };
        _browser.NavigationCompleted += (_, args) =>
        {
            if (args.IsSuccess || args.Request is not { } request || !MacPdfJsServer.Instance.IsViewerAddress(request)) return;
            MacAppLog.Warn("Visor PDF: WebKit no pudo cargar " + request);
            LoadFailed?.Invoke();
        };
        _browser.NavigationStarted += (_, args) =>
        {
            // The viewer and its document stay; a link of the PDF to the web opens in the browser
            if (args.Request is not { } request || MacPdfJsServer.Instance.IsViewerAddress(request) || request.Scheme == "about") return;
            args.Cancel = true;
            // Clear() blanks the page with a document of its own: that is not a link of the PDF (it used to open the default browser when the window closed)
            if (_blanking) return;
            if (request.Scheme is "http" or "https" or "mailto") OpenExternal(request);
        };
    }

    /// <summary>The page being read and the page count, as pdf.js reports them.</summary>
    public event Action<string, int, int>? PageChanged;

    /// <summary>WebKit could not load the viewer (the page stays blank): the caller shows something else.</summary>
    public event Action? LoadFailed;

    /// <summary>Raised with the path of the PDF once the annotations are written to it.</summary>
    public event Action<string>? Saved;

    public string? CurrentPath { get; private set; }

    public static bool IsAvailable => MacPdfJsServer.Instance.IsAvailable;

    /// <param name="page">Page to open at; 0 or 1 = the first.</param>
    /// <param name="search">Words to look for when it opens (pdf.js marks them and goes to the first).</param>
    public void Load(string path, int page = 0, string? search = null)
    {
        var server = MacPdfJsServer.Instance;
        server.Unregister(_token);
        CurrentPath = path;
        _token = server.Register(path, _annotate, _annotate ? BuildSettingsScript(_settings?.Invoke()) : null, SaveAsync);
        _pendingUrl = server.ViewerUrl(_token, page, search);
        NavigatePending();
    }

    /// <summary>Lets go of the document: the address no longer serves it.</summary>
    public void Clear()
    {
        MacPdfJsServer.Instance.Unregister(_token);
        _token = null;
        CurrentPath = null;
        _pendingUrl = null;
        if (_browser.AdapterInfo is not null)
        {
            _blanking = true;
            try { _browser.NavigateToString("<html></html>"); } catch { }
            Dispatcher.UIThread.Post(() => _blanking = false, DispatcherPriority.Background);
        }
    }

    public async Task<(int Page, int Total)> GetPageAsync()
    {
        if (_browser.AdapterInfo is null) return (0, 0);
        string? result;
        try { result = await _browser.InvokeScript("(() => { const a = window.PDFViewerApplication; return a && a.pdfDocument ? (a.page + '/' + a.pagesCount) : ''; })()"); }
        catch { return (0, 0); }
        var parts = (result ?? "").Trim('"').Split('/');
        return parts.Length == 2 && int.TryParse(parts[0], out var page) && int.TryParse(parts[1], out var total) ? (page, total) : (0, 0);
    }

    /// <summary>Scrolls the open document to the page (1-based).</summary>
    public async Task GoToPageAsync(int page)
    {
        if (_browser.AdapterInfo is null || page < 1) return;
        try { await _browser.InvokeScript($"if (window.PDFViewerApplication && PDFViewerApplication.pdfDocument) PDFViewerApplication.page = {page};"); }
        catch (Exception ex) { MacAppLog.Warn("Visor PDF: no se pudo ir a la página: " + ex.Message); }
    }

    public async Task<bool> HasUnsavedChangesAsync()
    {
        if (!_annotate || _browser.AdapterInfo is null || CurrentPath is null) return false;
        try { return (await _browser.InvokeScript(UnsavedScript))?.Trim('"') == "true"; }
        catch { return false; }
    }

    /// <summary>pdf.js' own save, which reaches the app through the local server; true once the file on disk has the annotations.</summary>
    public async Task<bool> SaveAsync(bool reloadAfterSave)
    {
        if (!_annotate || _browser.AdapterInfo is null) return false;
        _reloadAfterSave = reloadAfterSave;
        var completion = _saveCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await _browser.InvokeScript("PDFViewerApplication.downloadOrSave()");
            var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(60)));
            if (finished == completion.Task) return completion.Task.Result;
            MacAppLog.Warn("Anotar PDF: tiempo agotado esperando el PDF guardado de pdf.js.");
            return false;
        }
        finally
        {
            _saveCompletion = null;
            _reloadAfterSave = true;
        }
    }

    private void NavigatePending()
    {
        if (_pendingUrl is not { } url || _browser.AdapterInfo is null) return;
        _pendingUrl = null;
        try { _browser.Navigate(new Uri(url)); }
        catch (Exception ex) { MacAppLog.Error("Visor PDF: no se pudo abrir: " + ex); }
    }

    private void OnMessage(string? message)
    {
        if (string.IsNullOrEmpty(message) || _token is null) return;
        if (message.StartsWith("pdfpage:", StringComparison.Ordinal))
        {
            var parts = message["pdfpage:".Length..].Split('/');
            // A late message of a document shown earlier carries another token
            if (parts.Length == 3 && parts[2] == _token && int.TryParse(parts[0], out var page) && int.TryParse(parts[1], out var total) && CurrentPath is { } path)
                PageChanged?.Invoke(path, page, total);
        }
        else if (message.StartsWith("pdfsaved:", StringComparison.Ordinal) && message.EndsWith(":" + _token, StringComparison.Ordinal))
            _ = AfterSaveAsync(message.StartsWith("pdfsaved:ok:", StringComparison.Ordinal));
    }

    /// <summary>Called by the server with the PDF that pdf.js produced: the marks are added and the original replaced in one step.</summary>
    private async Task<bool> SaveAsync(string produced, string marksJson)
    {
        var target = CurrentPath;
        if (target is null) return false;
        try
        {
            var marks = JsonSerializer.Deserialize<List<PdfMark>>(marksJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            var staging = Path.Combine(Path.GetDirectoryName(target)!, "~" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(produced, staging, overwrite: true);
                var added = marks.Count > 0 ? await Task.Run(() => PdfMarks.Apply(staging, marks)) : 0;
                await Task.Run(() => Scrinium.Search.Extraction.ExtractionServices.Handwriting?.Carry(target, staging));
                File.Move(staging, target, overwrite: true);
                MacAppLog.Info("Anotar PDF: guardado " + target + (added > 0 ? $" (con {added} subrayado(s) o tachado(s))" : ""));
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
            return true;
        }
        catch (Exception ex)
        {
            MacAppLog.Error("Anotar PDF: no se pudo guardar " + target + ": " + ex);
            return false;
        }
    }

    private async Task AfterSaveAsync(bool ok)
    {
        var target = CurrentPath;
        var reload = _reloadAfterSave;
        _saveCompletion?.TrySetResult(ok);
        if (!ok || target is null) return;
        Saved?.Invoke(target);
        if (!reload) return;
        // Reading it back from disk proves the save and resets pdf.js' record of changes; the reader stays on the same page
        var position = await GetPageAsync();
        Load(target, position.Page);
    }

    private static void OpenExternal(Uri uri)
    {
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(start);
        }
        catch (Exception ex) { MacAppLog.Warn("Visor PDF: no se pudo abrir " + uri + ": " + ex.Message); }
    }

    /// <summary>
    /// What pdf.js' tools start with (Anaquel for Windows, BuildSettingsScript): the highlight palette in pdf.js' own preferences, the default color of each
    /// tool and the size of text and ink; the colors of the underline and strike-out.
    /// </summary>
    internal static string BuildSettingsScript(MacPdfAnnotationSettings? settings)
    {
        if (settings is null) return "";
        static string? Hex(string? value) => value?.ToLowerInvariant() switch
        {
            null or "" or "system" => null,
            "black" => "#000000",
            "blue" => "#1E66D0",
            "green" => "#2E9E44",
            "red" => "#D92B2B",
            _ => MacPdfHighlightPalette.IsHexColor(value) ? value : null,
        };
        static string Quote(string value) => "\"" + value + "\"";
        var palette = (settings.HighlightColors ?? new Dictionary<string, string>())
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Key.IndexOfAny(new[] { '=', ',', '"' }) < 0 && MacPdfHighlightPalette.IsHexColor(pair.Value))
            .ToList();
        // Parameter ids of pdf.js: FREETEXT_SIZE 11, FREETEXT_COLOR 12, INK_COLOR 21, INK_THICKNESS 22, HIGHLIGHT_COLOR 31
        var defaults = new List<string>();
        var highlight = MacPdfHighlightPalette.ResolveHex(settings.HighlightColor, settings.HighlightColors);
        if (MacPdfHighlightPalette.IsHexColor(highlight)) defaults.Add("[31," + Quote(highlight) + "]");
        if (Hex(settings.InkColor) is { } ink) defaults.Add("[21," + Quote(ink) + "]");
        if (settings.InkThickness > 0) defaults.Add("[22," + Math.Min(settings.InkThickness, 100) + "]");
        if (Hex(settings.NoteTextColor) is { } text) defaults.Add("[12," + Quote(text) + "]");
        if (settings.NoteFontSize > 0) defaults.Add("[11," + Math.Min(settings.NoteFontSize, 200) + "]");
        var colors = palette.Count == 0 ? null
            : string.Join(",", palette.Select(pair => pair.Key + "=" + pair.Value)) +
              ",yellow_HCM=#FFFFCC,green_HCM=#53FFBC,blue_HCM=#80EBFF,pink_HCM=#F6B8FF,red_HCM=#C50043"; // high-contrast variants keep pdf.js' own

        var script = new StringBuilder("(() => {");
        script.Append("window.__aqColors = { underline: \"#1E66D0\", strike: \"#D92B2B\" };");
        if (colors is not null)
            script.Append("try { const k = 'pdfjs.preferences'; const p = JSON.parse(localStorage.getItem(k) || '{}'); p.highlightEditorColors = ")
                  .Append(Quote(colors)).Append("; localStorage.setItem(k, JSON.stringify(p)); } catch (e) {}");
        if (defaults.Count > 0)
            script.Append("const defaults = [").Append(string.Join(",", defaults)).Append("];")
                  .Append("const hook = () => { const app = window.PDFViewerApplication; if (!app || !app.eventBus) { setTimeout(hook, 20); return; }")
                  // The editor types register when the first page layer renders: defaults set earlier are lost. The toolbar only learns of them from this event.
                  .Append(" let mgr = null, done = false; app.eventBus.on('annotationeditoruimanager', e => { mgr = e.uiManager; done = false; });")
                  .Append(" app.eventBus.on('annotationeditorlayerrendered', () => { if (done || !mgr) return; done = true;")
                  .Append(" for (const [t, v] of defaults) { try { mgr.updateParams(t, v); } catch (x) {} }")
                  .Append(" app.eventBus.dispatch('annotationeditorparamschanged', { source: app, details: defaults }); }); };")
                  .Append("hook();");
        script.Append("})();");
        return script.ToString();
    }
}
