using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

/// <summary>«Convertir a ePub» with several files of the same type (Anaquel 2.5.0): one ePub with all of them, or one per file. Closes with true (one), false (each) or null (cancel).</summary>
internal sealed class EpubChoiceDialog : Window
{
    public EpubChoiceDialog(string message)
    {
        Title = "Convertir a ePub";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MinWidth = 430;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", MinWidth = 90, IsCancel = true };
        var each = new Button { Content = "Uno por fichero", MinWidth = 100 };
        var one = new Button { Content = "Un solo ePub", MinWidth = 100, IsDefault = true };
        cancel.Click += (_, _) => Close(null);
        each.Click += (_, _) => Close(false);
        one.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(each);
        buttons.Children.Add(one);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
