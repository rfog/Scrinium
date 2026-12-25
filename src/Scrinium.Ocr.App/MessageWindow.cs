using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Scrinium.Ocr.App;

/// <summary>A message with its buttons. Closing it is the last one.</summary>
internal sealed class MessageWindow : Window
{
    MessageWindow(string text, string[] buttons)
    {
        Title = AppInfo.Name;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Length; i++)
        {
            var at = i;
            var button = new Button { Content = buttons[i], IsDefault = i == 0, IsCancel = i == buttons.Length - 1, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == 0) button.Classes.Add("accent");
            button.Click += (_, _) => Close(at);
            row.Children.Add(button);
        }
        Content = new StackPanel { Margin = new Thickness(24), Spacing = 20, Children = { new SelectableTextBlock { Text = text, MaxWidth = 460, TextWrapping = TextWrapping.Wrap }, row } };
    }

    /// <returns>Which button, from 0.</returns>
    public static async Task<int> AskAsync(Window owner, string text, params string[] buttons)
    {
        if (buttons.Length == 0) buttons = new[] { "Aceptar" };
        return await new MessageWindow(text, buttons).ShowDialog<int?>(owner) ?? buttons.Length - 1;
    }
}
