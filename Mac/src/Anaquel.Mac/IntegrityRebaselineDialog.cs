using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class IntegrityRebaselineDialog : Window
{
    public IntegrityRebaselineDialog(IReadOnlyList<string> baseNames)
    {
        Title = "Recrear línea base";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var names = string.Join(", ", baseNames);
        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = $"La línea base de {names} es antigua y no contiene hashes de contenido. Al recrearla se aceptarán todos los cambios actuales de esas carpetas, incluidos los que no muestran diferencias de tamaño o fecha.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Solo se actualiza el estado de ScriniumMac; los archivos de origen no se modifican.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var confirm = new Button { Content = "Recrear línea base" };
        cancel.Click += (_, _) => Close(false);
        confirm.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
