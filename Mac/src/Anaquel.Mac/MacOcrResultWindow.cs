using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anaquel.Mac;

/// <summary>Lets the user correct OCR text before saving it as a separate Inbox document.</summary>
internal sealed class MacOcrResultWindow : Window
{
    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 16, Padding = new Avalonia.Thickness(14, 10), Classes = { "aq-reading" } };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Func<string, string> _save;

    public MacOcrResultWindow(string sourcePath, int pages, string text, Func<string, string> save)
    {
        _save = save;
        Title = "Texto reconocido — " + Path.GetFileName(sourcePath);
        Width = 820;
        Height = 640;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _text.Text = text;

        var info = new TextBlock
        {
            Text = $"{Path.GetFileName(sourcePath)} · {pages} página(s) · Revisa o corrige el texto antes de guardarlo.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 8),
        };
        var copy = new Button { Content = "Copiar" };
        copy.Click += async (_, _) =>
        {
            try
            {
                if (Clipboard is null) { _status.Text = "El portapapeles no está disponible."; return; }
                await Clipboard.SetTextAsync(_text.Text ?? string.Empty);
                _status.Text = "Texto copiado.";
            }
            catch (Exception ex) { _status.Text = "No se pudo copiar: " + ex.Message; }
        };
        var saveButton = new Button { Content = "Guardar como .txt en Inbox" };
        saveButton.Click += (_, _) =>
        {
            try
            {
                var path = _save(_text.Text ?? string.Empty);
                Close(path);
            }
            catch (Exception ex) { _status.Text = "No se pudo guardar: " + ex.Message; }
        };
        var close = new Button { Content = "Cerrar" };
        close.Click += (_, _) => Close();
        MacIcons.WithIcon(copy, "ContentCopy");
        MacIcons.WithIcon(saveButton, "TrayArrowDown");
        var footer = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        footer.Children.Add(copy);
        footer.Children.Add(saveButton);
        footer.Children.Add(close);
        footer.Children.Add(_status);
        var layout = new DockPanel { Margin = new Avalonia.Thickness(20, 14) };
        DockPanel.SetDock(info, Dock.Top);
        layout.Children.Add(info);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        // The text box scrolls by itself: inside another ScrollViewer it got unlimited width and never wrapped
        ScrollViewer.SetHorizontalScrollBarVisibility(_text, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        layout.Children.Add(_text);
        Content = layout;
    }
}
