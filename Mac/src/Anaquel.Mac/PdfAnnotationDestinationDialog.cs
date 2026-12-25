using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anaquel.Mac;

internal enum PdfAnnotationDestination
{
    InboxCopy,
    ReplaceOriginal,
}

internal sealed class PdfAnnotationDestinationDialog : Window
{
    public PdfAnnotationDestinationDialog(string sourcePath)
    {
        Title = "Guardar anotación PDF";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MinWidth = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = "Elige dónde guardar la anotación.",
            FontSize = 18,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
        });
        content.Children.Add(new TextBlock
        {
            Text = "PDF: " + Path.GetFileName(sourcePath),
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(new TextBlock
        {
            Text = "Reemplazar el original modifica el PDF de esa carpeta. Scrinium comprobará que no haya cambiado mientras preparaba el guardado; si detecta otra versión, la conservará.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", MinWidth = 88 };
        var copy = new Button { Content = "Guardar copia en Inbox", MinWidth = 154 };
        var replace = new Button { Content = "Reemplazar original", MinWidth = 154 };
        cancel.Click += (_, _) => Close(null);
        copy.Click += (_, _) => Close(PdfAnnotationDestination.InboxCopy);
        replace.Click += (_, _) => Close(PdfAnnotationDestination.ReplaceOriginal);
        buttons.Children.Add(cancel);
        buttons.Children.Add(copy);
        buttons.Children.Add(replace);
        content.Children.Add(buttons);
        Content = content;
    }
}
