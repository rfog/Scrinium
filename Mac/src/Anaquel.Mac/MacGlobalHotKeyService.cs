using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace Anaquel.Mac;

internal enum MacHotKeyAction { ToggleWindow = 1, QuickCapture = 2, Screenshot = 3, OpenFinder = 4 }

internal readonly record struct MacHotKeyChord(uint KeyCode, uint Modifiers)
{
    public string Identity => $"{Modifiers:X8}:{KeyCode:X4}";
}

/// <summary>Registers user-selected global shortcuts through Carbon's macOS hot-key API.</summary>
internal sealed class MacGlobalHotKeyService : IDisposable
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint KeyboardEventClass = 0x6B657962; // 'keyb'
    private const uint HotKeyPressedEventKind = 5;
    private const uint DirectObjectParameter = 0x2D2D2D2D; // '----'
    private const uint HotKeyIdType = 0x686B6964; // 'hkid'
    private const uint Exclusive = 1;
    private const uint CommandModifier = 1 << 8;
    private const uint ShiftModifier = 1 << 9;
    private const uint OptionModifier = 1 << 11;
    private const uint ControlModifier = 1 << 12;

    private static readonly IReadOnlyDictionary<string, uint> KeyCodes = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
    {
        ["A"] = 0, ["S"] = 1, ["D"] = 2, ["F"] = 3, ["H"] = 4, ["G"] = 5,
        ["Z"] = 6, ["X"] = 7, ["C"] = 8, ["V"] = 9, ["B"] = 11,
        ["Q"] = 12, ["W"] = 13, ["E"] = 14, ["R"] = 15, ["Y"] = 16, ["T"] = 17,
        ["1"] = 18, ["2"] = 19, ["3"] = 20, ["4"] = 21, ["6"] = 22, ["5"] = 23,
        ["="] = 24, ["9"] = 25, ["7"] = 26, ["-"] = 27, ["8"] = 28, ["0"] = 29,
        ["]"] = 30, ["O"] = 31, ["U"] = 32, ["["] = 33, ["I"] = 34, ["P"] = 35,
        ["L"] = 37, ["J"] = 38, ["'"] = 39, ["K"] = 40, [";"] = 41, ["\\"] = 42,
        [","] = 43, ["/"] = 44, ["N"] = 45, ["M"] = 46, ["."] = 47,
        ["Tab"] = 48, ["Space"] = 49, ["Grave"] = 50, ["Backspace"] = 51, ["Escape"] = 53,
        ["F1"] = 122, ["F2"] = 120, ["F3"] = 99, ["F4"] = 118, ["F5"] = 96, ["F6"] = 97,
        ["F7"] = 98, ["F8"] = 100, ["F9"] = 101, ["F10"] = 109, ["F11"] = 103, ["F12"] = 111,
    };

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EventHandlerCallback(IntPtr handlerCallRef, IntPtr eventRef, IntPtr userData);

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTypeSpec { public uint EventClass; public uint EventKind; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeHotKeyId { public uint Signature; public uint Id; }

    [DllImport(Carbon, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr GetApplicationEventTarget();

    [DllImport(Carbon, CallingConvention = CallingConvention.Cdecl)]
    private static extern int InstallEventHandler(IntPtr target, EventHandlerCallback callback, uint count,
        ref EventTypeSpec eventTypes, IntPtr userData, out IntPtr handlerRef);

    [DllImport(Carbon, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RemoveEventHandler(IntPtr handlerRef);

    [DllImport(Carbon, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RegisterEventHotKey(uint keyCode, uint modifiers, NativeHotKeyId hotKeyId,
        IntPtr target, uint options, out IntPtr hotKeyRef);

    [DllImport(Carbon, CallingConvention = CallingConvention.Cdecl)]
    private static extern int UnregisterEventHotKey(IntPtr hotKeyRef);

    [DllImport(Carbon, CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetEventParameter(IntPtr eventRef, uint name, uint desiredType, IntPtr actualType,
        uint bufferSize, IntPtr actualSize, out NativeHotKeyId data);

    private readonly Action<MacHotKeyAction> _onPressed;
    private readonly EventHandlerCallback _callback;
    private readonly List<IntPtr> _registered = new();
    private IntPtr _handlerRef;
    private bool _disposed;

    public IReadOnlyList<string> RegistrationErrors { get; private set; } = Array.Empty<string>();

    public MacGlobalHotKeyService(Action<MacHotKeyAction> onPressed,
        string toggleChord, string captureChord, string screenshotChord, string? finderChord = null)
    {
        _onPressed = onPressed;
        _callback = OnCarbonEvent;
        if (!OperatingSystem.IsMacOS())
        {
            RegistrationErrors = new[] { "Los atajos globales solo están disponibles en macOS." };
            return;
        }

        Register(toggleChord, MacHotKeyAction.ToggleWindow);
        Register(captureChord, MacHotKeyAction.QuickCapture);
        Register(screenshotChord, MacHotKeyAction.Screenshot);
        if (!string.IsNullOrWhiteSpace(finderChord)) Register(finderChord, MacHotKeyAction.OpenFinder); // empty = not wanted
        RegistrationErrors = _registrationErrors.ToArray();
    }

    private readonly List<string> _registrationErrors = new();

    public static bool TryParseChord(string? text, out MacHotKeyChord chord, out string error)
    {
        chord = default;
        error = "";
        if (string.IsNullOrWhiteSpace(text)) { error = "Escribe una combinación de teclas."; return false; }
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) { error = "Incluye al menos un modificador y una tecla, por ejemplo Control+Option+W."; return false; }

        uint modifiers = 0;
        string? key = null;
        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "command": case "cmd": case "meta": modifiers |= CommandModifier; break;
                case "control": case "ctrl": modifiers |= ControlModifier; break;
                case "option": case "alt": modifiers |= OptionModifier; break;
                case "shift": modifiers |= ShiftModifier; break;
                default:
                    if (key is not null) { error = "La combinación solo puede tener una tecla principal."; return false; }
                    key = part;
                    break;
            }
        }

        if ((modifiers & (CommandModifier | ControlModifier)) == 0)
        {
            error = "Incluye Command o Control para que el atajo funcione en todas las versiones de macOS compatibles.";
            return false;
        }
        if (key is null || !KeyCodes.TryGetValue(key, out var keyCode))
        {
            error = "La tecla principal no está admitida. Usa una letra, un número, F1–F12, Space, Tab o Escape.";
            return false;
        }
        chord = new MacHotKeyChord(keyCode, modifiers);
        return true;
    }

    private void Register(string chordText, MacHotKeyAction action)
    {
        if (!TryParseChord(chordText, out var chord, out var error))
        {
            var message = $"{action}: {error}";
            _registrationErrors.Add(message);
            MacAppLog.Warn("Atajo global no registrado: " + message);
            return;
        }
        if (_handlerRef == IntPtr.Zero)
        {
            var target = GetApplicationEventTarget();
            var eventType = new EventTypeSpec { EventClass = KeyboardEventClass, EventKind = HotKeyPressedEventKind };
            var status = InstallEventHandler(target, _callback, 1, ref eventType, IntPtr.Zero, out _handlerRef);
            if (status != 0)
            {
                var message = $"No se pudo instalar el controlador de atajos globales (Carbon {status}).";
                _registrationErrors.Add(message);
                MacAppLog.Warn("Atajo global no registrado: " + message);
                _handlerRef = IntPtr.Zero;
                return;
            }
        }

        var id = new NativeHotKeyId { Signature = 0x416E6171, Id = (uint)action }; // 'Anaq'
        var registerStatus = RegisterEventHotKey(chord.KeyCode, chord.Modifiers, id, GetApplicationEventTarget(), Exclusive, out var hotKeyRef);
        if (registerStatus != 0)
        {
            var message = $"No se pudo registrar {chordText} para {action} (Carbon {registerStatus}); puede estar ocupado por otra app.";
            _registrationErrors.Add(message);
            MacAppLog.Warn("Atajo global no registrado: " + message);
            return;
        }
        _registered.Add(hotKeyRef);
        MacAppLog.Info($"Atajo global registrado: {chordText} ({action}).");
    }

    private int OnCarbonEvent(IntPtr handlerCallRef, IntPtr eventRef, IntPtr userData)
    {
        var status = GetEventParameter(eventRef, DirectObjectParameter, HotKeyIdType, IntPtr.Zero,
            (uint)Marshal.SizeOf<NativeHotKeyId>(), IntPtr.Zero, out var id);
        if (status == 0 && Enum.IsDefined(typeof(MacHotKeyAction), (int)id.Id))
        {
            var action = (MacHotKeyAction)id.Id;
            MacAppLog.Info($"Atajo global recibido: {action}.");
            Dispatcher.UIThread.Post(() => _onPressed(action));
        }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var hotKey in _registered) UnregisterEventHotKey(hotKey);
        _registered.Clear();
        if (_handlerRef != IntPtr.Zero) RemoveEventHandler(_handlerRef);
        _handlerRef = IntPtr.Zero;
        GC.KeepAlive(_callback);
    }
}
