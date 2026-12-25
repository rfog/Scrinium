using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class SharedProfileReloadConfirmationDialog : Window
{
    public SharedProfileReloadConfirmationDialog(int bases, int feeds, int rules)
    {
        Title = "Cargar configuración compartida";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Se cargarán {bases} base(s), {feeds} feed(s) y {rules} regla(s) desde scrinium-shared.json al perfil local de este Mac.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Se reemplazarán las preferencias compartidas actuales. El Inbox, los índices, los alias, las rutas locales de herramientas y las claves del Llavero seguirán siendo propios de este Mac. Los documentos de las bases no se modifican.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.85,
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar", MinWidth = 90 };
        var load = new Button { Content = "Cargar", MinWidth = 100 };
        cancel.Click += (_, _) => Close(false);
        load.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(load);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
