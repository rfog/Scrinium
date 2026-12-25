using Scrinium.Feeds;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

/// <summary>
/// «Estilo de los Markdown» (port of Anaquel 1.9.6): the CSS of the rendered Markdown previews, editable. Starts with the built-in one; saving it unchanged
/// keeps following the built-in one (so its improvements arrive), and «Restaurar el de serie» goes back to it. Returns the CSS, "" for the built-in one,
/// or null when cancelled.
/// </summary>
internal sealed class MarkdownCssDialog : Window
{
    private readonly TextBox _css = new()
    {
        AcceptsReturn = true,
        TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
        FontFamily = "Menlo, monospace",
        MinHeight = 380,
    };

    public MarkdownCssDialog(string? current)
    {
        Title = "Estilo de los Markdown";
        Width = 720;
        Height = 620;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _css.Text = string.IsNullOrWhiteSpace(current) ? MarkdownView.DefaultCss : current;

        var restore = new Button { Content = "Restaurar el de serie" };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        restore.Click += (_, _) => _css.Text = MarkdownView.DefaultCss;
        MacIcons.WithIcon(restore, "Restore");
        MacDialogLayout.MarkButtons(cancel, save);
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) =>
        {
            var text = _css.Text ?? "";
            Close(string.Equals(text.Trim(), MarkdownView.DefaultCss.Trim(), StringComparison.Ordinal) ? "" : text);
        };
        // macOS order: the secondary action on the left, Cancelar and Guardar on the right
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(cancel);
        right.Children.Add(save);
        var buttons = new DockPanel { Margin = new Avalonia.Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        restore.HorizontalAlignment = HorizontalAlignment.Left;
        buttons.Children.Add(restore);
        var root = new DockPanel { Margin = new Avalonia.Thickness(18, 16) };
        var help = new TextBlock
        {
            Text = "CSS de la vista previa de los ficheros .md. Se aplica al volver a seleccionar un Markdown. Es de este Mac (no se comparte).",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 8),
            Opacity = 0.8,
        };
        DockPanel.SetDock(help, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(help);
        root.Children.Add(buttons);
        root.Children.Add(_css);
        Content = root;
    }
}
