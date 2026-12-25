using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class WebCaptureDialog : Window
{
    private readonly TextBox _url = new() { MinWidth = 440, PlaceholderText = "https://…" };
    private readonly CheckBox _pdf = new() { Content = "PDF", IsChecked = true };
    private readonly CheckBox _markdown = new() { Content = "Markdown (.md)", IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, IsVisible = false };
    private readonly Button _capture = new() { Content = "Guardar" };
    private CancellationTokenSource? _cts;

    public WebCaptureDialog(Func<string, bool, bool, CancellationToken, Task<string>> capture, string? initialUrl = null)
    {
        Title = "Guardar una página web";
        Width = 600;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _url.Text = initialUrl;
        var panel = MacDialogLayout.Page();
        panel.Children.Add(MacDialogLayout.Heading("Dirección de la página", top: false));
        _url.MinWidth = 0;
        panel.Children.Add(_url);
        panel.Children.Add(MacDialogLayout.Note("Se extrae el artículo legible, sin menús ni anuncios, y se guarda en el Inbox local."));
        var formats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        formats.Children.Add(new TextBlock { Text = "Guardar como", VerticalAlignment = VerticalAlignment.Center });
        formats.Children.Add(_pdf);
        formats.Children.Add(_markdown);
        panel.Children.Add(formats);
        panel.Children.Add(_progress);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var close = new Button { Content = "Cerrar" };
        _capture.Click += async (_, _) => await CaptureAsync(capture);
        close.Click += (_, _) => Close();
        MacIcons.WithIcon(_capture, "WebPlus");
        MacDialogLayout.MarkButtons(close, _capture);
        buttons.Children.Add(close);
        buttons.Children.Add(_capture);
        MacDialogLayout.Single(this, panel, buttons, _status);
        Closed += (_, _) => _cts?.Cancel();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close(); // closing also cancels a capture in progress
        };
    }

    private async Task CaptureAsync(Func<string, bool, bool, CancellationToken, Task<string>> capture)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        var text = _url.Text?.Trim() ?? "";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _status.Text = "Escribe una dirección que empiece por http:// o https://.";
            return;
        }
        if (_pdf.IsChecked != true && _markdown.IsChecked != true)
        {
            _status.Text = "Selecciona PDF, Markdown o ambos.";
            return;
        }
        _cts = new CancellationTokenSource();
        _capture.Content = "Cancelar";
        _progress.IsVisible = true;
        _url.IsEnabled = _pdf.IsEnabled = _markdown.IsEnabled = false;
        string? saved = null;
        try { saved = _status.Text = await capture(uri.AbsoluteUri, _pdf.IsChecked == true, _markdown.IsChecked == true, _cts.Token); }
        catch (OperationCanceledException) { _status.Text = "Captura cancelada."; }
        catch (Exception ex) { _status.Text = "No se pudo guardar la página: " + ex.Message; }
        finally
        {
            _cts.Dispose(); _cts = null;
            _capture.Content = "Guardar";
            _progress.IsVisible = false;
            _url.IsEnabled = _pdf.IsEnabled = _markdown.IsEnabled = true;
        }

        // Done: the main window's status line says what was saved. A failure keeps the window open, with the reason, to correct the address and try again.
        if (saved is not null) Close(saved);
    }
}
