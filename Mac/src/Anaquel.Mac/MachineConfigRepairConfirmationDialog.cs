using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class MachineConfigRepairConfirmationDialog : Window
{
    public MachineConfigRepairConfirmationDialog(string error)
    {
        Title = "Reemplazar machine.json dañado";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = "machine.json no se pudo leer. Si continúas, se guardarán los ajustes actuales del Mac en su lugar; alias y opciones que no pudieron leerse pueden volver a sus valores predeterminados. El archivo original seguirá intacto si cancelas.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock { Text = error, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.72 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", MinWidth = 90 };
        var replace = new Button { Content = "Reemplazar", MinWidth = 100 };
        cancel.Click += (_, _) => Close(false);
        replace.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(replace);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
