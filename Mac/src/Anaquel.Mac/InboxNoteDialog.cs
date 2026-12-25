using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed record InboxNote(string Title, string Content);

internal sealed class InboxNoteDialog : Window
{
    private readonly TextBox _title = new() { MinWidth = 500, PlaceholderText = "Título" };
    private readonly TextBox _content = new()
    {
        AcceptsReturn = true,
        MinHeight = 360,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        FontFamily = "Menlo, monospace",
    };
    private readonly TextBlock _validation = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = Avalonia.Media.Brushes.IndianRed };
    private readonly Func<string, string?>? _validateContent;
    private readonly PreviewFindBar _find;

    public InboxNoteDialog(string title, string content, bool isNew, Func<string, string?>? validateContent = null, string? saveError = null)
    {
        _validateContent = validateContent;
        _find = new PreviewFindBar(() => _content);
        Title = isNew ? "Nueva nota del Inbox" : "Editar documento del Inbox";
        Width = 700;
        Height = 620;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _title.Text = title;
        _title.IsReadOnly = !isNew;
        _content.Text = content;
        _validation.Text = saveError ?? "";
        _content.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_validation.Text)) _validation.Text = "";
        };
        KeyDown += (_, e) =>
        {
            if (_find.HandleStepKey(e)) return;
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Meta) { e.Handled = true; _find.SetOpen(true); return; }
            if (!IsSaveShortcut(e.Key, e.KeyModifiers)) return;
            e.Handled = true;
            Save();
        };

        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = isNew ? "Título" : "Nombre del archivo (no se modifica)" });
        panel.Children.Add(_title);
        var contentHeader = new DockPanel();
        DockPanel.SetDock(_find.ToggleButton, Dock.Right);
        contentHeader.Children.Add(_find.ToggleButton);
        contentHeader.Children.Add(new TextBlock { Text = isNew ? "Contenido (Markdown o texto plano)" : "Contenido del archivo", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(contentHeader);
        panel.Children.Add(_find.Row);
        panel.Children.Add(_content);
        panel.Children.Add(_validation);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        Content = panel;
        _find.DocumentChanged();
    }

    private void Save()
    {
        if (string.IsNullOrWhiteSpace(_title.Text)) return;
        var content = _content.Text ?? "";
        var error = _validateContent?.Invoke(content);
        if (error is not null) { _validation.Text = error; return; }
        Close(new InboxNote(_title.Text.Trim(), content));
    }

    internal static bool IsSaveShortcut(Key key, KeyModifiers modifiers) => key == Key.S && modifiers == KeyModifiers.Meta;
}
