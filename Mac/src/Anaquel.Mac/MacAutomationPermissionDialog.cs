using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class MacAutomationPermissionDialog : Window
{
    public MacAutomationPermissionDialog()
    {
        Title = "Permiso de Automatización";
        Width = 480;
        MinWidth = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(22) };
        panel.Children.Add(new TextBlock
        {
            Text = "Para copiar una selección de otra app, Scrinium necesita enviar ⌘C mediante System Events. El permiso de Finder es independiente.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Abre Automatización y permite a ScriniumMac controlar System Events. Después, vuelve a Scrinium y repite la captura. macOS puede pedir que cierres y vuelvas a abrir Anaquel.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        var close = new Button { Content = "Ahora no" };
        var openSettings = new Button { Content = "Abrir Automatización…" };
        close.Click += (_, _) => Close(false);
        openSettings.Click += (_, _) =>
        {
            try
            {
                MacPrivacySettingsService.Open(MacPrivacySettingsPane.Automation);
                Close(true);
            }
            catch (Exception ex)
            {
                MacAppLog.Error("No se pudo abrir Automatización desde la captura rápida: " + ex);
                openSettings.IsEnabled = false;
                openSettings.Content = "No se pudo abrir Ajustes";
            }
        };
        buttons.Children.Add(close);
        buttons.Children.Add(openSettings);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
