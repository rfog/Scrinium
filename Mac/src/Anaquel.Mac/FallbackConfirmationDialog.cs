using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

/// <summary>«¿Seguir con el modelo predeterminado?» when a task's model fails (Anaquel 2.1.0). «No» is the default answer.</summary>
internal sealed class FallbackConfirmationDialog : Window
{
    public FallbackConfirmationDialog(string message, string accept = "Sí, usar el predeterminado")
    {
        Title = "IA";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MinWidth = 430;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var no = new Button { Content = "No", MinWidth = 90 };
        var yes = new Button { Content = accept, MinWidth = 100 };
        no.Click += (_, _) => Close(false);
        yes.Click += (_, _) => Close(true);
        // Intro and Esc both answer «No»: sending the text to another model, perhaps a paid one, needs a deliberate click
        no.IsDefault = true;
        no.IsCancel = true;
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
