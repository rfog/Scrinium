using Avalonia.Input;

namespace Anaquel.Mac;

/// <summary>Converts one pressed key chord into the persisted Carbon hot-key format.</summary>
internal static class MacGlobalHotKeyCapturePolicy
{
    public static bool ConflictsWithGlobal(string globalChord, KeyGesture applicationGesture)
    {
        if (!MacGlobalHotKeyService.TryParseChord(globalChord, out var global, out _) ||
            !TryFormat(applicationGesture.Key, applicationGesture.KeyModifiers, out var localText, out _) ||
            !MacGlobalHotKeyService.TryParseChord(localText, out var local, out _)) return false;
        return string.Equals(global.Identity, local.Identity, StringComparison.Ordinal);
    }

    public static bool TryFormat(Key key, KeyModifiers modifiers, out string chord, out string error)
    {
        chord = string.Empty;
        error = string.Empty;
        if (IsModifierKey(key)) return false;

        var keyName = KeyName(key);
        if (keyName is null)
        {
            error = "Esa tecla no se puede usar en un atajo global. Prueba una letra, un número o F1–F12.";
            return false;
        }

        var parts = new List<string>(5);
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Command");
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Control");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Option");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (!parts.Contains("Command") && !parts.Contains("Control"))
        {
            error = "Incluye ⌘ o Control y pulsa una tecla principal.";
            return false;
        }

        parts.Add(keyName);
        var candidate = string.Join("+", parts);
        if (!MacGlobalHotKeyService.TryParseChord(candidate, out _, out error)) return false;
        chord = candidate;
        return true;
    }

    public static bool IsModifierKey(Key key) => key is Key.LeftShift or Key.RightShift or
        Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    private static string? KeyName(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return key.ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((int)key - (int)Key.D0).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (key is >= Key.F1 and <= Key.F12) return key.ToString();
        return key switch
        {
            Key.Space => "Space",
            Key.Tab => "Tab",
            Key.Escape => "Escape",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe => "\\",
            Key.OemQuestion => "/",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemTilde => "Grave",
            _ => null,
        };
    }
}
