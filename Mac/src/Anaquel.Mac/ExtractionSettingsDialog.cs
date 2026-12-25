using Avalonia.Controls;
using Avalonia.Layout;
using Scrinium.Search.Extraction;

namespace Anaquel.Mac;

internal sealed class ExtractionSettings
{
    public long TextMb { get; set; } = 500;
    public long XmlPartMb { get; set; } = 100;
    public long EpubChapterMb { get; set; } = 20;
    public long ZipEntryMb { get; set; } = 2048;
    public long ZipTotalMb { get; set; } = 10240;
    public long ZipCharsM { get; set; } = 50;
    public long HighlightCharsM { get; set; } = 2;
    public long PreviewCharsM { get; set; } = 2;
    public string ExtraTextExtensions { get; set; } = "";
}

internal sealed class ExtractionSettingsDialog : Window
{
    private readonly List<(string Label, TextBox Box, long Maximum)> _values = new();
    private readonly TextBox _extensions = new() { MinWidth = 400, PlaceholderText = ".log, .tex" };
    private readonly TextBlock _error = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    private readonly CheckBox _lamina = new()
    {
        Content = new TextBlock { Text = "Leer el texto de los PDF con LaminaPDF (experimental)", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
    };

    /// <summary>The choice of this Mac (machine.json, not the limits): valid when the dialog was saved.</summary>
    public bool LaminaPdfText => _lamina.IsChecked == true;

    public ExtractionSettingsDialog(ExtractionSettings settings, bool laminaPdfText)
    {
        Title = "Límites de extracción";
        Width = 570;
        Height = 700;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = MacDialogLayout.Page();
        panel.Children.Add(MacDialogLayout.Note("Controla cuánto lee Scrinium al indexar, mostrar extractos y preparar vistas previas. El valor 0 significa sin límite."));
        panel.Children.Add(MacDialogLayout.Heading("Tamaño de lo que se lee"));
        AddLimit(panel, "Texto, HTML y RTF (MiB)", settings.TextMb, long.MaxValue / (1024L * 1024));
        AddLimit(panel, "Una parte XML de Office/ODF (MiB)", settings.XmlPartMb, long.MaxValue / (1024L * 1024));
        AddLimit(panel, "Un capítulo EPUB (MiB)", settings.EpubChapterMb, long.MaxValue / (1024L * 1024));
        AddLimit(panel, "Una entrada ZIP (MiB)", settings.ZipEntryMb, long.MaxValue / (1024L * 1024));
        AddLimit(panel, "ZIP completo (MiB)", settings.ZipTotalMb, long.MaxValue / (1024L * 1024));
        panel.Children.Add(MacDialogLayout.Heading("Texto (millones de caracteres)"));
        AddLimit(panel, "Extraído de un ZIP", settings.ZipCharsM, 2000);
        AddLimit(panel, "Que examina el resaltador", settings.HighlightCharsM, 2000);
        AddLimit(panel, "Vista previa", settings.PreviewCharsM, 2000);
        var reset = new Button { Content = "Valores por defecto", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        reset.Click += (_, _) => ResetToDefaults();
        panel.Children.Add(MacIcons.WithIcon(reset, "Restore"));
        panel.Children.Add(MacDialogLayout.Heading("PDF"));
        _lamina.IsChecked = laminaPdfText;
        panel.Children.Add(_lamina);
        panel.Children.Add(MacDialogLayout.Note("Más rápido y con las palabras cortadas a final de línea juntas. Si no puede con un fichero, se lee como siempre. Es de este Mac y vale para los PDF nuevos o cambiados; para los demás hay que reconstruir el índice."));
        panel.Children.Add(MacDialogLayout.Heading("Otros tipos como texto"));
        panel.Children.Add(MacDialogLayout.Note("Extensiones adicionales tratadas como texto plano (vacío = ninguna):"));
        _extensions.Text = settings.ExtraTextExtensions;
        _extensions.MinWidth = 0;
        panel.Children.Add(_extensions);
        panel.Children.Add(MacDialogLayout.Note("Tipos compatibles con los extractores integrados:"));
        panel.Children.Add(new TextBlock
        {
            Text = string.Join("  ", ExtractorRegistry.CreateDefault(new ITextExtractor[]
            {
                new MacLegacyWordTextExtractor(Path.Combine(Path.GetTempPath(), "ScriniumMac-ExtractionSettings")),
                new MacLegacyOfficeTextExtractor(Path.Combine(Path.GetTempPath(), "ScriniumMac-ExtractionSettings")),
            }).SupportedExtensions),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.75,
            FontFamily = "Menlo, monospace",
            FontSize = 11,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        buttons.Children.Add(cancel); buttons.Children.Add(save);
        MacDialogLayout.Single(this, panel, buttons, _error);
    }

    private void AddLimit(StackPanel panel, string label, long value, long maximum)
    {
        var box = new TextBox { Width = 140, Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        _values.Add((label, box, maximum));
        panel.Children.Add(MacDialogLayout.Labeled(label, box, 300));
    }

    private void ResetToDefaults()
    {
        var defaults = new ExtractionSettings();
        var values = new[]
        {
            defaults.TextMb, defaults.XmlPartMb, defaults.EpubChapterMb, defaults.ZipEntryMb, defaults.ZipTotalMb,
            defaults.ZipCharsM, defaults.HighlightCharsM, defaults.PreviewCharsM,
        };
        for (var i = 0; i < _values.Count; i++) _values[i].Box.Text = values[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
        _extensions.Text = defaults.ExtraTextExtensions;
        _error.Text = "";
    }

    private void Save()
    {
        var parsed = new List<long>();
        foreach (var (label, box, maximum) in _values)
        {
            if (!long.TryParse(box.Text?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) || value < 0 || value > maximum)
            {
                _error.Text = $"{label}: escribe un entero entre 0 y {maximum:N0}.";
                return;
            }
            parsed.Add(value);
        }
        var extensions = (_extensions.Text ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.StartsWith('.') ? value : "." + value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (extensions.Any(value => value.Length < 2 || value.Length > 20 || !value.StartsWith('.') || value[1..].Contains('.') ||
                                   value.Any(character => !char.IsLetterOrDigit(character) && character != '.')))
        {
            _error.Text = "Escribe extensiones sencillas, por ejemplo .log o .tex.";
            return;
        }
        Close(new ExtractionSettings
        {
            TextMb = parsed[0], XmlPartMb = parsed[1], EpubChapterMb = parsed[2], ZipEntryMb = parsed[3], ZipTotalMb = parsed[4],
            ZipCharsM = parsed[5], HighlightCharsM = parsed[6], PreviewCharsM = parsed[7], ExtraTextExtensions = string.Join(" ", extensions),
        });
    }
}
