using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal enum PdfRotationDestination
{
    InboxCopy,
    ReplaceOriginal,
}

internal sealed class PdfRotationDestinationDialog : Window
{
    public PdfRotationDestinationDialog(string sourcePath)
    {
        Title = "Guardar páginas giradas";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MinWidth = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = "Elige dónde guardar el giro de las páginas.",
            FontSize = 18,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
        });
        content.Children.Add(new TextBlock { Text = "PDF: " + Path.GetFileName(sourcePath), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = "Reemplazar el original lo modifica. Scrinium comprueba que sus bytes no hayan cambiado durante la operación; si detecta otra versión, cancela el reemplazo.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", MinWidth = 88 };
        var copy = new Button { Content = "Guardar copia en Inbox", MinWidth = 154 };
        var replace = new Button { Content = "Girar original", MinWidth = 124 };
        cancel.Click += (_, _) => Close(null);
        copy.Click += (_, _) => Close(PdfRotationDestination.InboxCopy);
        replace.Click += (_, _) => Close(PdfRotationDestination.ReplaceOriginal);
        buttons.Children.Add(cancel);
        buttons.Children.Add(copy);
        buttons.Children.Add(replace);
        content.Children.Add(buttons);
        Content = content;
    }
}
