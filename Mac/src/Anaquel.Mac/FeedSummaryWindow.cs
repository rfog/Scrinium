using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Anaquel.Mac;

internal sealed class FeedSummaryWindow : Window
{
    private readonly Func<CancellationToken, Task<(string? Markdown, string Status)>> _generate;
    private readonly Func<string, string?, string> _save;
    private readonly TextBox _summary = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        FontSize = 16, Padding = new Thickness(14, 10), Classes = { "aq-reading" } };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _busy = new() { Height = 4, IsIndeterminate = true, IsVisible = false };
    private readonly Button _regenerate = new() { Content = "Regenerar" };
    private readonly Button _copy = new() { Content = "Copiar" };
    private readonly Button _saveButton = new() { Content = "Guardar .md" };
    private CancellationTokenSource? _active;
    private string? _savedName;

    public FeedSummaryWindow(string title,
        Func<CancellationToken, Task<(string? Markdown, string Status)>> generate,
        Func<string, string?, string> save)
    {
        Title = "Resumen — " + title;
        Width = 760;
        Height = 640;
        MinWidth = 480;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _generate = generate;
        _save = save;

        var content = new DockPanel { Margin = new Thickness(20, 14), LastChildFill = true };
        var entryTitle = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 15,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(entryTitle, Dock.Top);
        content.Children.Add(entryTitle);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        _regenerate.Click += async (_, _) => await GenerateAsync();
        _copy.Click += async (_, _) => await CopyAsync();
        _saveButton.Click += (_, _) => Save();
        var close = new Button { Content = "Cerrar" };
        close.Click += (_, _) => Close();
        MacIcons.WithIcon(_regenerate, "Refresh");
        MacIcons.WithIcon(_copy, "ContentCopy");
        MacIcons.WithIcon(_saveButton, "ContentSaveOutline");
        actions.Children.Add(_regenerate);
        actions.Children.Add(_copy);
        actions.Children.Add(_saveButton);
        actions.Children.Add(close);
        DockPanel.SetDock(actions, Dock.Top);
        content.Children.Add(actions);
        _busy.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(_busy, Dock.Bottom);
        content.Children.Add(_busy);
        _status.Foreground = Brushes.Gray;
        _status.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(_status, Dock.Bottom);
        content.Children.Add(_status);
        // The text box scrolls by itself: inside another ScrollViewer it got unlimited width and never wrapped
        ScrollViewer.SetHorizontalScrollBarVisibility(_summary, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        content.Children.Add(_summary);
        Content = content;

        Opened += async (_, _) => await GenerateAsync();
        Closed += (_, _) => _active?.Cancel();
    }

    private async Task GenerateAsync()
    {
        _active?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _active = cancellation;
        _regenerate.IsEnabled = _saveButton.IsEnabled = false;
        _busy.IsVisible = true;
        _status.Text = "Generando resumen…";
        try
        {
            var outcome = await _generate(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _status.Text = outcome.Status;
            if (string.IsNullOrWhiteSpace(outcome.Markdown)) return;
            _summary.Text = outcome.Markdown;
            Save(automatic: true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { _status.Text = "No se pudo generar el resumen: " + ex.Message; }
        finally
        {
            if (ReferenceEquals(_active, cancellation)) _active = null;
            if (!cancellation.IsCancellationRequested)
            {
                _busy.IsVisible = false;
                _regenerate.IsEnabled = _saveButton.IsEnabled = true;
            }
        }
    }

    private void Save(bool automatic = false)
    {
        var markdown = _summary.Text ?? "";
        if (string.IsNullOrWhiteSpace(markdown))
        {
            if (!automatic) _status.Text = "No hay nada que guardar.";
            return;
        }
        try
        {
            _savedName = _save(markdown, _savedName);
            _status.Text = $"Resumen guardado: {_savedName}" + (automatic ? " (puedes editarlo y pulsar «Guardar»)." : ".");
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar el resumen: " + ex.Message; }
    }

    private async Task CopyAsync()
    {
        var markdown = _summary.Text ?? "";
        if (markdown.Length == 0) return;
        try
        {
            if (Clipboard is null) throw new InvalidOperationException("El portapapeles no está disponible.");
            await Clipboard.SetTextAsync(markdown);
            _status.Text = "Copiado al portapapeles.";
        }
        catch (Exception ex) { _status.Text = "No se pudo copiar: " + ex.Message; }
    }
}
