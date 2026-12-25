namespace Anaquel.Mac;

internal sealed class MacPdfAnnotationSettings
{
    public string HighlightColor { get; set; } = "yellow";
    public Dictionary<string, string> HighlightColors { get; set; } = MacPdfHighlightPalette.Defaults();
    public string NoteTextColor { get; set; } = "system";
    public int NoteFontSize { get; set; } = 13;
    public string InkColor { get; set; } = "red";
    public int InkThickness { get; set; } = 3;

    public MacPdfAnnotationSettings Copy() => new()
    {
        HighlightColor = HighlightColor,
        HighlightColors = new Dictionary<string, string>(HighlightColors ?? MacPdfHighlightPalette.Defaults(), StringComparer.OrdinalIgnoreCase),
        NoteTextColor = NoteTextColor,
        NoteFontSize = NoteFontSize,
        InkColor = InkColor,
        InkThickness = InkThickness,
    };

    public string? Validate()
    {
        HighlightColors = MacPdfHighlightPalette.Normalize(HighlightColors);
        if (!HighlightColors.ContainsKey(HighlightColor))
            return "El color de resaltado no está admitido.";
        if (!MacPdfAnnotationSettingsDialog.NoteColors.Contains(NoteTextColor, StringComparer.OrdinalIgnoreCase) && !MacPdfHighlightPalette.IsHexColor(NoteTextColor))
            return "El color del texto de nota no está admitido.";
        if (NoteFontSize is < 8 or > 36) return "El tamaño del texto de nota debe estar entre 8 y 36 puntos.";
        if (!MacPdfAnnotationSettingsDialog.InkColors.Contains(InkColor, StringComparer.OrdinalIgnoreCase) && !MacPdfHighlightPalette.IsHexColor(InkColor)) return "El color del lápiz no está admitido.";
        if (InkThickness is < 1 or > 24) return "El grosor del lápiz debe estar entre 1 y 24 puntos.";
        return null;
    }
}

internal sealed record MacPdfAnnotationSettingsSelection(string HighlightColor, string NoteTextColor, int NoteFontSize,
    string InkColor, int InkThickness, Dictionary<string, string> HighlightColors);

internal sealed class MacPdfAnnotationSettingsDialog : Avalonia.Controls.Window
{
    internal static readonly string[] HighlightColors = MacPdfHighlightPalette.HighlightColors;
    internal static readonly string[] NoteColors = MacPdfHighlightPalette.NoteColors;
    internal static readonly string[] InkColors = MacPdfHighlightPalette.InkColors;
    private readonly Avalonia.Controls.ComboBox _highlight = new();
    private readonly Avalonia.Controls.TextBox _customHighlight = new() { Width = 120, PlaceholderText = "#RRGGBB" };
    private readonly Avalonia.Controls.ComboBox _noteColor = new() { ItemsSource = NoteColors };
    private readonly Avalonia.Controls.TextBox _customNoteColor = new() { Width = 120, PlaceholderText = "#RRGGBB opcional" };
    private readonly Avalonia.Controls.TextBox _fontSize = new() { Width = 100 };
    private readonly Avalonia.Controls.ComboBox _inkColor = new() { ItemsSource = InkColors };
    private readonly Avalonia.Controls.TextBox _customInkColor = new() { Width = 120, PlaceholderText = "#RRGGBB opcional" };
    private readonly Avalonia.Controls.TextBox _inkThickness = new() { Width = 100 };
    private readonly Avalonia.Controls.TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = Avalonia.Media.Brushes.Firebrick };
    private readonly Dictionary<string, string> _highlightColors;

    public MacPdfAnnotationSettingsDialog(MacPdfAnnotationSettings settings)
    {
        Title = "Anotaciones PDF";
        Width = 420;
        SizeToContent = Avalonia.Controls.SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner;
        _highlightColors = MacPdfHighlightPalette.Normalize(settings.HighlightColors);
        _highlight.ItemsSource = _highlightColors.Keys.ToArray();
        _highlight.SelectedItem = _highlightColors.ContainsKey(settings.HighlightColor) ? settings.HighlightColor : _highlightColors.Keys.First();
        _noteColor.SelectedItem = NoteColors.FirstOrDefault(color => color.Equals(settings.NoteTextColor, StringComparison.OrdinalIgnoreCase)) ?? "system";
        if (MacPdfHighlightPalette.IsHexColor(settings.NoteTextColor)) _customNoteColor.Text = settings.NoteTextColor;
        _fontSize.Text = settings.NoteFontSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _inkColor.SelectedItem = InkColors.FirstOrDefault(color => color.Equals(settings.InkColor, StringComparison.OrdinalIgnoreCase)) ?? "red";
        if (MacPdfHighlightPalette.IsHexColor(settings.InkColor)) _customInkColor.Text = settings.InkColor;
        _inkThickness.Text = settings.InkThickness.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var panel = new Avalonia.Controls.StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(20) };
        panel.Children.Add(new Avalonia.Controls.TextBlock { Text = "Color del resaltado" });
        panel.Children.Add(_highlight);
        var customRow = new Avalonia.Controls.StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        customRow.Children.Add(_customHighlight);
        var addHighlight = new Avalonia.Controls.Button { Content = "Añadir color…" };
        addHighlight.Click += (_, _) => AddCustomHighlight();
        customRow.Children.Add(addHighlight);
        panel.Children.Add(customRow);
        panel.Children.Add(new Avalonia.Controls.TextBlock { Text = "Añade colores personalizados en formato hexadecimal #RRGGBB. La paleta importada desde Scrinium se conserva." });
        panel.Children.Add(new Avalonia.Controls.TextBlock { Text = "Color del texto de nota (system sigue el tema de macOS)" });
        panel.Children.Add(_noteColor);
        panel.Children.Add(_customNoteColor);
        panel.Children.Add(new Avalonia.Controls.TextBlock { Text = "Tamaño de nota (8–36 pt)" });
        panel.Children.Add(_fontSize);
        panel.Children.Add(new Avalonia.Controls.TextBlock { Text = "Color del lápiz" });
        panel.Children.Add(_inkColor);
        panel.Children.Add(_customInkColor);
        panel.Children.Add(new Avalonia.Controls.TextBlock { Text = "Grosor del lápiz (1–24 pt)" });
        panel.Children.Add(_inkThickness);
        panel.Children.Add(_status);
        var actions = new Avalonia.Controls.StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Avalonia.Controls.Button { Content = "Cancelar" };
        var save = new Avalonia.Controls.Button { Content = "Guardar", IsDefault = true };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        panel.Children.Add(actions);
        Content = panel;
    }

    private void Save()
    {
        var noteHex = _customNoteColor.Text?.Trim();
        if (!string.IsNullOrEmpty(noteHex) && !MacPdfHighlightPalette.IsHexColor(noteHex))
        {
            _status.Text = "El color de nota personalizado debe usar formato #RRGGBB.";
            return;
        }
        var inkHex = _customInkColor.Text?.Trim();
        if (!string.IsNullOrEmpty(inkHex) && !MacPdfHighlightPalette.IsHexColor(inkHex))
        {
            _status.Text = "El color de lápiz personalizado debe usar formato #RRGGBB.";
            return;
        }
        if (!int.TryParse(_fontSize.Text?.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var size) || size is < 8 or > 36)
        {
            _status.Text = "El tamaño de nota debe estar entre 8 y 36 puntos.";
            return;
        }
        if (!int.TryParse(_inkThickness.Text?.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var thickness) || thickness is < 1 or > 24)
        {
            _status.Text = "El grosor del lápiz debe estar entre 1 y 24 puntos.";
            return;
        }
        Close(new MacPdfAnnotationSettingsSelection(_highlight.SelectedItem?.ToString() ?? _highlightColors.Keys.First(),
            string.IsNullOrEmpty(noteHex) ? _noteColor.SelectedItem?.ToString() ?? "system" : noteHex.ToUpperInvariant(),
            size, string.IsNullOrEmpty(inkHex) ? _inkColor.SelectedItem?.ToString() ?? "red" : inkHex.ToUpperInvariant(), thickness,
            new Dictionary<string, string>(_highlightColors, StringComparer.OrdinalIgnoreCase)));
    }

    private void AddCustomHighlight()
    {
        var color = _customHighlight.Text?.Trim().ToUpperInvariant();
        if (!MacPdfHighlightPalette.IsHexColor(color))
        {
            _status.Text = "Escribe un color hexadecimal válido, por ejemplo #8A5CF6.";
            return;
        }
        var key = "personalizado";
        for (var suffix = 2; _highlightColors.ContainsKey(key); suffix++) key = $"personalizado {suffix}";
        _highlightColors[key] = color!;
        _highlight.ItemsSource = _highlightColors.Keys.ToArray();
        _highlight.SelectedItem = key;
        _customHighlight.Text = "";
        _status.Text = "Color añadido a la paleta.";
    }
}
