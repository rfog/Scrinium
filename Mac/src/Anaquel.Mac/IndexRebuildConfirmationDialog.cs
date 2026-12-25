using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class IndexRebuildConfirmationDialog : Window
{
    public IndexRebuildConfirmationDialog(string indexName)
    {
        Title = "Reconstruir índice";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        MinWidth = 430;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Se eliminará y volverá a crear el índice local de «{indexName}». La operación puede tardar. Los documentos originales no se modifican.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", MinWidth = 90 };
        var rebuild = new Button { Content = "Reconstruir", MinWidth = 100 };
        cancel.Click += (_, _) => Close(false);
        rebuild.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(rebuild);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
