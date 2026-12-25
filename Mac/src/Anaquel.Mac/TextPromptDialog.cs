using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class TextPromptDialog : Window
{
    private readonly TextBox _value = new() { MinWidth = 360 };

    /// <param name="selectLength">How many leading characters start selected (a file's name without its extension); null = all.</param>
    public TextPromptDialog(string title, string prompt, string value, int? selectLength = null)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _value.Text = value;
        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = prompt });
        panel.Children.Add(_value);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        var save = new Button { Content = "Guardar", IsDefault = true };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Close(string.IsNullOrWhiteSpace(_value.Text) ? null : _value.Text.Trim());
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) =>
        {
            _value.Focus();
            _value.SelectionStart = 0;
            _value.SelectionEnd = selectLength is { } length && length >= 0 && length <= value.Length ? length : value.Length;
        };
    }

    /// <summary>What starts selected when renaming: the name without its extension, so typing does not lose it; everything for a folder or a name that is only an extension (.DS_Store).</summary>
    public static int NameSelection(string name, bool isFolder)
    {
        var stem = Path.GetFileNameWithoutExtension(name).Length;
        return isFolder || stem == 0 ? name.Length : stem;
    }
}
