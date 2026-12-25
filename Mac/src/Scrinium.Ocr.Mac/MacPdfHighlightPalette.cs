using System.Text.RegularExpressions;

namespace Anaquel.Mac;

internal static class MacPdfHighlightPalette
{
    /// <summary>The names the Swift helper knows.</summary>
    internal static readonly string[] HighlightColors = { "yellow", "green", "blue", "pink", "red" };
    internal static readonly string[] NoteColors = { "system", "black", "blue", "green", "red" };
    internal static readonly string[] InkColors = { "red", "blue", "green", "black" };

    private static readonly Regex HexPattern = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static Dictionary<string, string> Defaults() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["yellow"] = "#FFFF98",
        ["green"] = "#53FFBC",
        ["blue"] = "#80EBFF",
        ["pink"] = "#FFCBE6",
        ["red"] = "#FF4F5F",
    };

    internal static bool IsHexColor(string? value) => value is not null && HexPattern.IsMatch(value);

    internal static Dictionary<string, string> Normalize(IEnumerable<KeyValuePair<string, string>>? colors)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (colors is not null)
        {
            foreach (var (name, value) in colors)
            {
                var key = name?.Trim();
                if (string.IsNullOrWhiteSpace(key) || key.Length > 80 || key.IndexOfAny(new[] { '=', ',' }) >= 0 ||
                    !IsHexColor(value) || result.ContainsKey(key)) continue;
                result[key] = value.ToUpperInvariant();
            }
        }
        if (result.Count == 0) return Defaults();
        return result;
    }

    internal static string SelectKey(string? requested, IReadOnlyDictionary<string, string> colors)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var value = requested.Trim();
            if (colors.ContainsKey(value)) return colors.Keys.First(key => key.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (IsHexColor(value))
            {
                var existing = colors.FirstOrDefault(pair => pair.Value.Equals(value, StringComparison.OrdinalIgnoreCase)).Key;
                if (!string.IsNullOrEmpty(existing)) return existing;
                var key = "personalizado";
                for (var suffix = 2; colors.ContainsKey(key); suffix++) key = $"personalizado {suffix}";
                if (colors is Dictionary<string, string> mutable) mutable[key] = value.ToUpperInvariant();
                return key;
            }
        }
        return colors.Keys.First();
    }

    internal static string ResolveHex(string? selected, IReadOnlyDictionary<string, string>? colors)
    {
        if (colors is not null && !string.IsNullOrWhiteSpace(selected) && colors.TryGetValue(selected, out var value) && IsHexColor(value))
            return value.ToUpperInvariant();
        return Defaults()["yellow"];
    }
}
