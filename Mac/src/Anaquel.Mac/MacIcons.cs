using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anaquel.Mac;

/// <summary>
/// Icon buttons in the style of Anaquel for Windows. A text button keeps its text as the label (shown as the tooltip, together with its description) and
/// shows an icon instead; the code that changes the text of a button («Cancelar OCR», «★ Favorito»…) keeps working, because a new text only changes the
/// label and, through the button's chooser, the icon.
/// </summary>
internal static partial class MacIcons
{
    public const string IconClass = "aq-icon";
    public const string RailClass = "aq-rail";
    public const string OnClass = "aq-on";

    private sealed class State
    {
        public string Label = "";
        public string? Description;
        public Func<string, string> IconFor = _ => "";
        public bool WithText;
        public bool Updating;
    }

    private static readonly ConditionalWeakTable<Button, State> States = new();
    private static readonly Dictionary<string, Geometry> Geometries = new(StringComparer.Ordinal);

    public static Geometry Geometry(string name)
    {
        if (!Geometries.TryGetValue(name, out var geometry))
        {
            if (!PathData.TryGetValue(name, out var data))
            {
                MacAppLog.Warn("Icono desconocido: " + name);
                data = PathData["HelpCircleOutline"];
            }
            Geometries[name] = geometry = Avalonia.Media.Geometry.Parse(data);
        }
        return geometry;
    }

    public static PathIcon Icon(string name, double size = 18) =>
        new() { Data = Geometry(name), Width = size, Height = size };

    /// <summary>The text of a button turned into an icon (its <c>Content</c> is the icon).</summary>
    public static string LabelOf(Button button) =>
        States.TryGetValue(button, out var state) ? state.Label : button.Content as string ?? "";

    /// <summary>
    /// Shows <paramref name="icon"/> instead of the text of <paramref name="button"/>. The tooltip is the text and, after a dash, the tooltip it already had.
    /// Texts set later go through <paramref name="iconFor"/>, which returns the icon for them (or "" for the usual one); by default «Cancelar…» shows a stop
    /// sign and «Pausar…» a pause sign. With <paramref name="withText"/> the text stays beside the icon.
    /// </summary>
    public static Button Iconize(Button button, string icon, Func<string, string?>? iconFor = null, bool withText = false, string cssClass = IconClass)
    {
        var state = States.GetValue(button, _ => new State());
        state.Label = button.Content as string ?? state.Label;
        state.Description ??= ToolTip.GetTip(button) as string;
        state.WithText = withText;
        state.IconFor = label => iconFor?.Invoke(label) is { Length: > 0 } chosen ? chosen : DefaultIconFor(label) ?? icon;
        if (!button.Classes.Contains(cssClass)) button.Classes.Add(cssClass);
        Apply(button, state);
        button.PropertyChanged += (_, change) =>
        {
            if (state.Updating) return;
            if (change.Property == ContentControl.ContentProperty && change.NewValue is string label)
            {
                state.Label = label;
                Apply(button, state);
            }
        };
        return button;
    }

    /// <summary>Sets the description shown after the label in the tooltip.</summary>
    public static void Describe(Button button, string description)
    {
        if (!States.TryGetValue(button, out var state)) { ToolTip.SetTip(button, description); return; }
        state.Description = description;
        ToolTip.SetTip(button, TipFor(state));
    }

    /// <summary>A normal button with the icon before its text, as the buttons of the windows of Anaquel for Windows.</summary>
    public static Button WithIcon(Button button, string icon, Func<string, string?>? iconFor = null) =>
        Iconize(button, icon, iconFor, withText: true, cssClass: TextClass);

    public const string TextClass = "aq-text";

    /// <summary>A row of buttons that wraps when the window is narrow.</summary>
    public static WrapPanel Row(params Control[] controls)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }

    /// <summary>The band of a window's toolbar: the tint of the bars, a line below and the controls in a row that wraps.</summary>
    public static Border Bar(params Control[] controls)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4 };
        foreach (var control in controls)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(control);
        }
        return new Border
        {
            Background = ChromeBrush,
            BorderBrush = DividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 6),
            Child = row,
        };
    }

    public static Button Create(string icon, string label, string? description = null, string cssClass = IconClass)
    {
        var button = new Button { Content = label };
        if (description is not null) ToolTip.SetTip(button, description);
        return Iconize(button, icon, cssClass: cssClass);
    }

    private static string? DefaultIconFor(string label) =>
        label.StartsWith("Cancelar", StringComparison.Ordinal) ? "StopCircleOutline" :
        label.StartsWith("Pausar", StringComparison.Ordinal) ? "Pause" : null;

    private static string TipFor(State state)
    {
        var label = state.Label.Trim().TrimStart('☆', '★', '▸', '▾').Trim();
        return string.IsNullOrWhiteSpace(state.Description) || state.Description == state.Label ? label : label + " — " + state.Description;
    }

    private static void Apply(Button button, State state)
    {
        state.Updating = true;
        try
        {
            var icon = Icon(state.IconFor(state.Label));
            if (state.WithText)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                row.Children.Add(icon);
                row.Children.Add(new TextBlock { Text = state.Label, VerticalAlignment = VerticalAlignment.Center });
                button.Content = row;
            }
            else button.Content = icon;
            ToolTip.SetTip(button, TipFor(state));
            Avalonia.Automation.AutomationProperties.SetName(button, state.Label);
        }
        finally { state.Updating = false; }
    }

    /// <summary>A thin vertical line between groups of a toolbar.</summary>
    public static Control Separator(bool vertical = true) => new Border
    {
        Width = vertical ? 1 : double.NaN,
        Height = vertical ? 20 : 1,
        Margin = vertical ? new Thickness(6, 0) : new Thickness(6, 6),
        Background = DividerBrush,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Tint of the bars (works on light and dark).</summary>
    public static IBrush ChromeBrush { get; } = new SolidColorBrush(Color.FromArgb(0x12, 0x80, 0x80, 0x80));
    public static IBrush DividerBrush { get; } = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));
}
