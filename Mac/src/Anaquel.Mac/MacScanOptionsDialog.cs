using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed class MacScanOptionsDialog : Window
{
    private readonly ComboBox _thickness = new() { ItemsSource = new[] { "Fino — más delgado que el impreso", "Normal — el del impreso", "Grueso — más oscuro, para un original débil" } };
    private readonly ComboBox _background = new() { ItemsSource = new[] { "Compacta — el archivo más pequeño", "Normal", "Fina — fondo y fotos más nítidos" } };
    private readonly CheckBox _removeSpecks = new() { Content = "Reducir ruido y motas" };

    public MacScanOptionsDialog(string about, int thickness, int background, bool removeSpecks)
    {
        Title = "Crear PDF con OCR";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _thickness.SelectedIndex = Math.Clamp(thickness, 0, 2);
        _background.SelectedIndex = Math.Clamp(background, 0, 2);
        _removeSpecks.IsChecked = removeSpecks;

        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(20) };
        panel.Children.Add(new TextBlock { Text = about, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Grosor del texto", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        panel.Children.Add(_thickness);
        panel.Children.Add(new TextBlock { Text = "Fondo y calidad de imagen", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        panel.Children.Add(_background);
        panel.Children.Add(_removeSpecks);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var create = new Button { Content = "Crear PDF", IsDefault = true };
        cancel.Click += (_, _) => Close(null);
        create.Click += (_, _) => Close(new MacScanOptions(Math.Clamp(_thickness.SelectedIndex, 0, 2),
            Math.Clamp(_background.SelectedIndex, 0, 2), _removeSpecks.IsChecked == true));
        actions.Children.Add(cancel);
        actions.Children.Add(create);
        panel.Children.Add(actions);
        Content = panel;
    }
}
