using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class AppQuitConfirmationDialog : Window
{
    public AppQuitConfirmationDialog(bool audio, int jobs)
    {
        Title = "Salir de Scrinium";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = (audio ? "Hay audios procesándose. " : "")
                + (jobs == 1 ? "Hay un trabajo en la cola (OCR u otro). " : jobs > 1 ? $"Hay {jobs} trabajos en la cola (OCR u otros). " : "")
                + "Si sales, se cancelará lo que no haya terminado y no se retomará al volver a abrir; los archivos originales se conservan.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Seguir procesando", IsCancel = true, IsDefault = true };
        var quit = new Button { Content = "Salir" };
        cancel.Click += (_, _) => Close(false);
        quit.Click += (_, _) => Close(true);
        actions.Children.Add(cancel);
        actions.Children.Add(quit);
        panel.Children.Add(actions);
        Content = panel;
    }
}
