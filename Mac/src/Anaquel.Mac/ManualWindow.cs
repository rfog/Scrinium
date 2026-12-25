using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Scrinium.Feeds;

namespace Anaquel.Mac;

/// <summary>
/// The user manual (port of Anaquel 1.13.0): docs/MANUAL.md, embedded in the program so it always matches the version, in its own window (F1 or
/// Ayuda ▸ Manual de Scrinium), with the search box of the preview. The page has no scripts of its own (MarkdownView's policy); the headings' ids, which
/// the index links need and the sanitiser drops, and the marking of matches are injected from here.
/// </summary>
internal sealed class ManualWindow : Window
{
    /// <summary>GitHub-style ids (lower case, no punctuation, hyphens), as the links of the index expect.</summary>
    private const string HeadingIds =
        "document.querySelectorAll('h1,h2,h3,h4').forEach(function(h){h.id=h.textContent.trim().toLowerCase().replace(/[^\\p{L}\\p{N} \\-]/gu,'').replace(/ /g,'-');});";

    private static ManualWindow? _open;
    private readonly NativeWebView _viewer = new();
    private readonly PreviewFindBar _find;
    private string? _pending;

    public static void ShowSingle(Window owner)
    {
        if (_open is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        _open = new ManualWindow { WindowStartupLocation = WindowStartupLocation.CenterOwner };
        _open.Closed += (_, _) => _open = null;
        _open.Show(owner);
    }

    private ManualWindow()
    {
        Title = "Manual de Scrinium";
        Width = 900;
        Height = 760;
        MinWidth = 520;
        MinHeight = 400;
        _find = new PreviewFindBar(() => _viewer);

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Avalonia.Thickness(10, 8) };
        top.Children.Add(_find.ToggleButton);
        top.Children.Add(new TextBlock { Text = "⌘F busca en el manual; Intro, la siguiente coincidencia.", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_find.Row, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(_find.Row);
        layout.Children.Add(_viewer);
        Content = layout;

        _viewer.AdapterCreated += (_, _) => Dispatcher.UIThread.Post(Navigate);
        _viewer.NavigationStarted += (_, args) =>
        {
            // Only the page itself and its own anchors; links to the web open in the browser
            if (args.Request is not { } request || IsManualPage(request)) return;
            args.Cancel = true;
            if (request.Scheme is "http" or "https") Open(request);
        };
        _viewer.NavigationCompleted += async (_, _) =>
        {
            try { await _viewer.InvokeScript(HeadingIds); }
            catch (Exception ex) { MacAppLog.Warn("Manual: no se pudieron poner los anclajes del índice: " + ex.Message); }
            _find.DocumentChanged();
        };
        KeyDown += (_, e) =>
        {
            if (_find.HandleStepKey(e)) return;
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Meta) { _find.SetOpen(true); e.Handled = true; }
            else if (e.Key == Key.Escape && !_find.IsOpen) { Close(); e.Handled = true; }
        };

        var css = MarkdownView.DefaultCss + "\nbody { max-width: 860px; margin: 0 auto; }";
        // Without a target the anchors of the index scroll inside the page instead of asking for a new window
        _pending = MarkdownView.ToPage(ReadManual(), "Manual de Scrinium", css).Replace("<base target=\"_blank\">", "");
        _find.DocumentChanged();
    }

    /// <summary>The text of the manual embedded in this build.</summary>
    internal static string ReadManual()
    {
        using var stream = typeof(ManualWindow).Assembly.GetManifestResourceStream("Manual.md");
        if (stream is null) return "# Manual\n\nEste programa no lleva el manual incluido.";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static bool IsManualPage(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp && uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && uri.Port == 12345 && uri.AbsolutePath == "/" ||
        uri.Scheme == "about";

    private void Navigate()
    {
        if (_pending is not { } html || _viewer.AdapterInfo is null) return;
        _pending = null;
        try { _viewer.NavigateToString(html); }
        catch (Exception ex) { MacAppLog.Error("Manual: no se pudo mostrar: " + ex); }
    }

    private static void Open(Uri uri)
    {
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(start);
        }
        catch (Exception ex) { MacAppLog.Warn("Manual: no se pudo abrir " + uri + ": " + ex.Message); }
    }
}
