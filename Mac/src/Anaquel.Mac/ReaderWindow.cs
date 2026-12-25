using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Scrinium.Core.Config;

namespace Anaquel.Mac;

/// <summary>
/// The server's feed reader (/lector) in a window of its own, as in Windows, and the same window for the web apps of the NAS (CruciGramix, rePub). The page is the server's: it runs its scripts and keeps its session in
/// WebKit, and macOS must trust the server's certificate (its authority in the Keychain, as for Safari). Only the server's own addresses load here; the
/// rest opens in the default browser.
/// </summary>
internal sealed class ReaderWindow : Window
{
    private static readonly Dictionary<string, ReaderWindow> Windows = new(StringComparer.Ordinal);
    private readonly NativeWebView _viewer = new();
    private readonly TextBlock _problem = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(24), MaxWidth = 640,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly string _address;
    private readonly string _name;

    /// <summary>One window per <paramref name="name"/> («Lector», «CruciGramix», «rePub»): it comes to the front, or opens again if its address has changed.</summary>
    /// <param name="place">Where it was the last time (null: centred); <paramref name="save"/> gets where it is when it closes.</param>
    public static void ShowSingle(string address, string name = "Lector", MainWindow.MacWindowPlace? place = null, Action<MainWindow.MacWindowPlace>? save = null)
    {
        Windows.TryGetValue(name, out var existing);
        if (existing is not null && existing._address == address)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        existing?.Close();
        var window = new ReaderWindow(address, name) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        window.Restore(place, save);
        Windows[name] = window;
        window.Closed += (sender, _) => { if (Windows.TryGetValue(name, out var open) && ReferenceEquals(open, sender)) Windows.Remove(name); };
        window.Show();
    }

    private ReaderWindow(string address, string name)
    {
        _address = address;
        _name = name;
        Title = name + " · Scrinium";
        Width = 1280;
        Height = 860;
        MinWidth = 420;
        MinHeight = 360;
        var layout = new Grid();
        layout.Children.Add(_viewer);
        layout.Children.Add(_problem);
        Content = layout;

        _viewer.AdapterCreated += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            try { _viewer.Navigate(new Uri(_address)); }
            catch (Exception ex) { MacAppLog.Error(_name + ": no se pudo abrir " + _address + ": " + ex); }
        });
        _viewer.NavigationStarted += (_, args) =>
        {
            if (args.Request is not { } request || ReaderAddress.SameServer(_address, request)) return;
            args.Cancel = true;
            Open(request);
        };
        // «Abrir el original» and the like ask for a new window: the server's own pages stay here, the rest goes to the browser
        _viewer.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (args.Request is not { } request) return;
            if (ReaderAddress.SameServer(_address, request)) _viewer.Navigate(request);
            else Open(request);
        };
        _viewer.NavigationCompleted += (_, args) =>
        {
            if (args.IsSuccess) { _problem.IsVisible = false; _viewer.IsVisible = true; return; }
            if (args.Request is { } request && !ReaderAddress.SameServer(_address, request)) return;
            MacAppLog.Warn(_name + ": no se pudo abrir " + _address);
            _problem.Text = "No se pudo abrir " + _name + " (" + _address + "). Comprueba que el servidor está encendido, que este Mac está en la misma red o en la VPN, " +
                            "y que confía en su certificado (la autoridad del servidor, /ca.cer, instalada en el Llavero y marcada como de confianza). Después, ⌘R.";
            _problem.IsVisible = true;
            _viewer.IsVisible = false;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Meta)
            {
                _problem.IsVisible = false;
                _viewer.IsVisible = true;
                try { _viewer.Navigate(new Uri(_address)); } catch (Exception ex) { MacAppLog.Warn(_name + ": " + ex.Message); }
                e.Handled = true;
            }
        };
    }

    /// <summary>Where it was, if that place is still on a screen (a display may be gone), and where it is when it closes.</summary>
    private void Restore(MainWindow.MacWindowPlace? place, Action<MainWindow.MacWindowPlace>? save)
    {
        if (place is { Width: >= 200, Height: >= 150 })
        {
            Width = place.Width;
            Height = place.Height;
            Opened += (_, _) =>
            {
                // At least its title bar on some screen, or it would open where nobody can reach it
                var bar = new Avalonia.PixelRect(place.X, place.Y, (int)place.Width, 40);
                if (Screens.All.Any(screen => screen.WorkingArea.Intersects(bar))) Position = new Avalonia.PixelPoint(place.X, place.Y);
                if (place.Maximized) WindowState = WindowState.Maximized;
            };
        }
        if (save is null) return;
        Closing += (_, _) =>
        {
            var maximized = WindowState == WindowState.Maximized;
            // Maximized, the size is the screen's: keep the last normal one
            if (!maximized && Width >= 200) save(new MainWindow.MacWindowPlace { X = Position.X, Y = Position.Y, Width = Width, Height = Height });
            else if (maximized && place is not null) save(new MainWindow.MacWindowPlace { X = place.X, Y = place.Y, Width = place.Width, Height = place.Height, Maximized = true });
        };
    }

    private static void Open(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(start);
        }
        catch (Exception ex) { MacAppLog.Warn("Lector: no se pudo abrir " + uri + ": " + ex.Message); }
    }
}
