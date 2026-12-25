using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Anaquel.Mac;

internal sealed class MacThemeSettingsDialog : Window
{
    private readonly ComboBox _base = new() { MinWidth = 250 };
    private readonly ComboBox _accent = new() { MinWidth = 250 };
    private readonly ComboBox _secondary = new() { MinWidth = 250 };
    private readonly ComboBox _contrast = new() { MinWidth = 250 };
    private readonly ComboBox _font = new() { MinWidth = 250 };
    private readonly ComboBox _fontSize = new() { MinWidth = 120 };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.75 };
    private readonly MacThemeSettings _settings;
    private bool _loading;

    public MacThemeSettingsDialog(MacThemeSettings settings)
    {
        _settings = MacThemeSettingsService.Normalize(settings);
        Title = "Apariencia";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _base.ItemsSource = new[] { "Sistema", "Claro", "Oscuro" };
        _base.SelectedIndex = _settings.Base switch { "Light" => 1, "Dark" => 2, _ => 0 };
        var accentChoices = new[] { "Del sistema" }.Concat(MacThemeSettingsService.AccentColors.Keys.OrderBy(name => name, StringComparer.Ordinal));
        if (_settings.Primary != "System" && !accentChoices.Contains(_settings.Primary, StringComparer.OrdinalIgnoreCase))
            accentChoices = accentChoices.Append(_settings.Primary);
        _accent.ItemsSource = accentChoices.ToArray();
        _accent.SelectedItem = _settings.Primary == "System" ? "Del sistema" : _settings.Primary;
        var secondaryChoices = MacThemeSettingsService.AccentColors.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        _secondary.ItemsSource = secondaryChoices.Append(_settings.Secondary).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _secondary.SelectedItem = _settings.Secondary;
        _contrast.ItemsSource = new[] { "Normal", "Alto" };
        _contrast.SelectedItem = _settings.Contrast == "High" ? "Alto" : "Normal";
        _font.ItemsSource = BuildFontChoices(_settings.FontFamily);
        _font.SelectedItem = string.IsNullOrWhiteSpace(_settings.FontFamily) ? "Predeterminada del sistema" : _settings.FontFamily;
        _fontSize.ItemsSource = new[] { 10, 11, 12, 13, 14, 15, 16, 18, 20 };
        _fontSize.SelectedItem = Math.Clamp((int)Math.Round(_settings.FontSize), 10, 20);

        var panel = MacDialogLayout.Page();
        panel.Children.Add(MacDialogLayout.Note("Los cambios se aplican al momento. Cancelar restaura la apariencia guardada."));
        panel.Children.Add(MacDialogLayout.Heading("Colores"));
        AddRow(panel, "Tema base", _base);
        AddRow(panel, "Color de énfasis", _accent);
        AddRow(panel, "Color secundario", _secondary);
        AddRow(panel, "Contraste", _contrast);
        panel.Children.Add(MacDialogLayout.Heading("Texto"));
        AddRow(panel, "Fuente", _font);
        AddRow(panel, "Tamaño", _fontSize, 120);
        panel.Children.Add(MacDialogLayout.Note("Sistema sigue el modo de macOS. El color secundario decora los títulos de los paneles; Alto aumenta el contraste tipográfico."));
        var reset = new Button { Content = "Valores por defecto", HorizontalAlignment = HorizontalAlignment.Left };
        reset.Click += (_, _) => Reset();
        panel.Children.Add(MacIcons.WithIcon(reset, "Restore"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Close(ReadSelection());
        MacDialogLayout.MarkButtons(cancel, save);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        MacDialogLayout.Single(this, panel, buttons, _status);

        _base.SelectionChanged += (_, _) => ApplyPreview();
        _accent.SelectionChanged += (_, _) => ApplyPreview();
        _secondary.SelectionChanged += (_, _) => ApplyPreview();
        _contrast.SelectionChanged += (_, _) => ApplyPreview();
        _font.SelectionChanged += (_, _) => ApplyPreview();
        _fontSize.SelectionChanged += (_, _) => ApplyPreview();
        Opened += (_, _) => ApplyPreview();
    }

    private static IEnumerable<string> BuildFontChoices(string selectedFont)
    {
        var choices = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase)
        {
            "Predeterminada del sistema", "Avenir Next", "Georgia", "Helvetica Neue", "Menlo",
        };
        try
        {
            foreach (var font in FontManager.Current.SystemFonts)
                if (!string.IsNullOrWhiteSpace(font.Name)) choices.Add(font.Name);
        }
        catch { }
        if (!string.IsNullOrWhiteSpace(selectedFont)) choices.Add(selectedFont);
        return choices;
    }

    private static void AddRow(StackPanel panel, string title, Control control, double width = 260)
    {
        control.MinWidth = 0;
        control.Width = width;
        panel.Children.Add(MacDialogLayout.Labeled(title, control, 145));
    }

    private void ApplyPreview()
    {
        if (_loading) return;
        MacThemeSettingsService.Apply(ReadSelection());
        _status.Text = $"Vista previa: tamaño {ReadSelection().FontSize} pt.";
    }

    private MacThemeSettings ReadSelection() => new()
    {
        Base = _base.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" },
        Primary = _accent.SelectedItem?.ToString() is { } accent && accent != "Del sistema" ? accent : "System",
        Secondary = _secondary.SelectedItem?.ToString() ?? "Blue",
        Contrast = _contrast.SelectedItem?.ToString() == "Alto" ? "High" : "Normal",
        FontFamily = _font.SelectedItem?.ToString() is { } font && font != "Predeterminada del sistema" ? font : "",
        FontSize = _fontSize.SelectedItem is int size ? size : 14,
    };

    private void Reset()
    {
        _loading = true;
        _base.SelectedIndex = 0;
        _accent.SelectedItem = "Del sistema";
        _secondary.SelectedItem = "Blue";
        _contrast.SelectedItem = "Normal";
        _font.SelectedItem = "Predeterminada del sistema";
        _fontSize.SelectedItem = 14;
        _loading = false;
        ApplyPreview();
    }
}
