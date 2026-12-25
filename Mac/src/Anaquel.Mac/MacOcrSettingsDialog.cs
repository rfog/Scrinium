using Avalonia.Controls;
using Avalonia.Layout;

namespace Anaquel.Mac;

internal sealed record MacOcrSettingsSelection(IReadOnlyList<string> Active, int MaxPages,
    int RenderWidth, int ScanThickness, int ScanBackground, bool ScanRemoveSpecks);

internal sealed class MacOcrSettingsDialog : Window
{
    private readonly List<(string Key, CheckBox Box)> _languages = MacOcrLanguages.Known
        .Select(language => (language.Key, new CheckBox { Content = language.Name })).ToList();
    private readonly TextBox _maxPages = new() { Width = 120 };
    private readonly TextBox _renderWidth = new() { Width = 120 };
    private readonly ComboBox _scanThickness = new() { Width = 320, ItemsSource = new[] { "Fino — más delgado que el impreso", "Normal — el del impreso", "Grueso — más oscuro, para un original débil" } };
    private readonly ComboBox _scanBackground = new() { Width = 320, ItemsSource = new[] { "Compacta — el archivo más pequeño", "Normal", "Fina — fondo y fotos más nítidos" } };
    private readonly CheckBox _removeSpecks = new() { Content = "Reducir ruido y motas en el PDF creado" };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = Avalonia.Media.Brushes.Firebrick };

    public MacOcrSettingsDialog(IReadOnlyList<string> active, int maxPages, int renderWidth,
        int scanThickness, int scanBackground, bool scanRemoveSpecks)
    {
        Title = "Configuración de OCR Vision";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        foreach (var (key, box) in _languages)
        {
            box.IsChecked = active.Contains(key);
            box.IsCheckedChanged += (_, _) =>
            {
                // At most three: each active language is one more reading of every scanned page
                if (box.IsChecked == true && _languages.Count(language => language.Box.IsChecked == true) > MacOcrLanguages.MaxActive)
                {
                    box.IsChecked = false;
                    _status.Text = $"Como mucho {MacOcrLanguages.MaxActive} idiomas activos: cada uno es una lectura más de cada página. Quita otro antes.";
                }
                else _status.Text = "";
            };
        }
        _maxPages.Text = maxPages.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _renderWidth.Text = renderWidth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _scanThickness.SelectedIndex = Math.Clamp(scanThickness, 0, 2);
        _scanBackground.SelectedIndex = Math.Clamp(scanBackground, 0, 2);
        _removeSpecks.IsChecked = scanRemoveSpecks;
        var panel = MacDialogLayout.Page();
        panel.Children.Add(MacDialogLayout.Note("Vision usa los idiomas seleccionados (como mucho tres) al reconocer documentos escaneados. Para un documento en otro idioma, usa «OCR en un idioma concreto» del menú contextual. Desactiva OCR en el menú Herramientas si no quieres ejecutarlo al indexar."));
        panel.Children.Add(MacDialogLayout.Heading("Idiomas"));
        var languages = new WrapPanel { ItemSpacing = 12, LineSpacing = 4 };
        foreach (var (_, box) in _languages) languages.Children.Add(box);
        panel.Children.Add(languages);
        panel.Children.Add(MacDialogLayout.Heading("Lectura"));
        panel.Children.Add(MacDialogLayout.Labeled("Máximo de páginas por PDF (0 = todas)", _maxPages, 260));
        panel.Children.Add(MacDialogLayout.Labeled("Ancho de renderizado (1000–5000 px)", _renderWidth, 260));
        panel.Children.Add(MacDialogLayout.Heading("PDF de páginas escaneadas"));
        panel.Children.Add(MacDialogLayout.Labeled("Texto", _scanThickness, 90));
        panel.Children.Add(MacDialogLayout.Labeled("Calidad", _scanBackground, 90));
        panel.Children.Add(_removeSpecks);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        MacDialogLayout.Single(this, panel, actions, _status);
    }

    private void Save()
    {
        var active = _languages.Where(language => language.Box.IsChecked == true).Select(language => language.Key).ToList();
        if (active.Count == 0)
        {
            _status.Text = "Selecciona al menos un idioma para OCR.";
            return;
        }
        if (!int.TryParse(_maxPages.Text?.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var maxPages) || maxPages is < 0 or > 100_000)
        {
            _status.Text = "El máximo de páginas debe ser un entero entre 0 y 100 000.";
            return;
        }
        if (!int.TryParse(_renderWidth.Text?.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var renderWidth) || renderWidth is < 1000 or > 5000)
        {
            _status.Text = "El ancho OCR debe estar entre 1000 y 5000 píxeles.";
            return;
        }
        Close(new MacOcrSettingsSelection(active,
            maxPages, renderWidth, Math.Clamp(_scanThickness.SelectedIndex, 0, 2), Math.Clamp(_scanBackground.SelectedIndex, 0, 2),
            _removeSpecks.IsChecked == true));
    }
}
