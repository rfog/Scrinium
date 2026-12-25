using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Anaquel.Mac;

internal sealed class MacThemeSettings
{
    public string Base { get; set; } = "System";
    public string Primary { get; set; } = "System";
    public string Secondary { get; set; } = "Blue";
    public string Contrast { get; set; } = "Normal";
    public string FontFamily { get; set; } = "";
    public double FontSize { get; set; } = 14;

    public MacThemeSettings Copy() => (MacThemeSettings)MemberwiseClone();
}

internal static class MacThemeSettingsService
{
    private static Style? _fontStyle;
    private static Style? _secondaryStyle;
    private static Style? _contrastStyle;
    private static readonly Dictionary<ThemeVariant, Color> OriginalAccents = new();
    private static readonly IReadOnlyDictionary<string, string> Accents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Blue"] = "#007AFF",
        ["Purple"] = "#7B61FF",
        ["Teal"] = "#008C95",
        ["Green"] = "#248A3D",
        ["Orange"] = "#C65300",
        ["Rose"] = "#C43D70",
    };

    public static IReadOnlyDictionary<string, string> AccentColors => Accents;

    public static MacThemeSettings Normalize(MacThemeSettings? settings)
    {
        settings ??= new MacThemeSettings();
        static string NormalizeColor(string? color, string fallback)
        {
            if (string.IsNullOrWhiteSpace(color)) return fallback;
            try { _ = Color.Parse(Accents.TryGetValue(color, out var hex) ? hex : color); return color; }
            catch { return fallback; }
        }
        var normalized = new MacThemeSettings
        {
            Base = settings.Base is "Light" or "Dark" ? settings.Base : "System",
            Primary = NormalizeColor(settings.Primary, "System"),
            Secondary = NormalizeColor(settings.Secondary, "Blue"),
            Contrast = settings.Contrast == "High" ? "High" : "Normal",
            FontFamily = (settings.FontFamily ?? "").Trim(),
            FontSize = double.IsFinite(settings.FontSize) && settings.FontSize is >= 10 and <= 20 ? settings.FontSize : 14,
        };
        if (normalized.FontFamily.Length > 100 || normalized.FontFamily.Contains('\n') || normalized.FontFamily.Contains('\r'))
            normalized.FontFamily = "";
        return normalized;
    }

    public static bool Apply(MacThemeSettings? settings)
    {
        var app = Application.Current;
        if (app is null) return false;
        var value = Normalize(settings);
        app.RequestedThemeVariant = value.Base switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        var fluent = app.Styles.OfType<FluentTheme>().FirstOrDefault();
        if (fluent is not null)
        {
            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                if (!fluent.Palettes.TryGetValue(variant, out var palette)) continue;
                if (!OriginalAccents.ContainsKey(variant)) OriginalAccents[variant] = palette.Accent;
                // The dark palette is declared in App.axaml only for the softer text; with no accent of its own there is nothing to restore
                if (value.Primary == "System" && OriginalAccents[variant] == default) continue;
                palette.Accent = value.Primary == "System"
                    ? OriginalAccents[variant]
                    : Color.Parse(Accents.TryGetValue(value.Primary, out var accent) ? accent : value.Primary);
            }
        }

        if (_fontStyle is not null) app.Styles.Remove(_fontStyle);
        var style = new Style(selector => selector.OfType<Control>());
        style.Setters.Add(new Setter(TextElement.FontSizeProperty, value.FontSize));
        if (value.FontFamily.Length > 0) style.Setters.Add(new Setter(TextElement.FontFamilyProperty, new FontFamily(value.FontFamily)));
        app.Styles.Add(style);
        _fontStyle = style;

        if (_secondaryStyle is not null) app.Styles.Remove(_secondaryStyle);
        var secondaryColor = Color.Parse(Accents.TryGetValue(value.Secondary, out var secondary) ? secondary : value.Secondary);
        var secondaryStyle = new Style(selector => selector.OfType<Border>().Class("anaquel-secondary-accent"));
        secondaryStyle.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(secondaryColor)));
        app.Styles.Add(secondaryStyle);
        _secondaryStyle = secondaryStyle;

        if (_contrastStyle is not null) app.Styles.Remove(_contrastStyle);
        if (value.Contrast == "High")
        {
            var dark = value.Base == "Dark" || value.Base == "System" && app.ActualThemeVariant == ThemeVariant.Dark;
            var contrast = new Style(selector => selector.OfType<TextBlock>());
            contrast.Setters.Add(new Setter(TextElement.ForegroundProperty, dark ? Brushes.White : Brushes.Black));
            contrast.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeight.SemiBold));
            app.Styles.Add(contrast);
            _contrastStyle = contrast;
        }
        else _contrastStyle = null;
        return true;
    }
}
