using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class InboxTextConflictDialog : Window
{
    public InboxTextConflictDialog(string fileName)
    {
        Title = "El archivo cambió";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = $"«{fileName}» se modificó fuera de Scrinium mientras estaba abierto. ¿Quieres reemplazar esa versión con el texto que tienes en el editor?",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var keepExternal = new Button { Content = "Conservar archivo" };
        var overwrite = new Button { Content = "Reemplazar archivo" };
        keepExternal.Click += (_, _) => Close(false);
        overwrite.Click += (_, _) => Close(true);
        actions.Children.Add(keepExternal);
        actions.Children.Add(overwrite);
        panel.Children.Add(actions);
        Content = panel;
    }
}
