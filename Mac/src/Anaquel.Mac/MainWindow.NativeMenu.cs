using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Collections;
using System.Collections.ObjectModel;
using System.Security;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private NativeMenu ConvertToNativeMenu(Menu source)
    {
        ClearNativeMenuObservers();
        var result = new NativeMenu();
        foreach (var entry in source.Items)
        {
            if (entry is Separator)
            {
                result.Items.Add(new NativeMenuItemSeparator());
                continue;
            }
            if (entry is not MenuItem item) continue;
            var native = new NativeMenuItem();
            ObserveNativeMenuItem(item, native);
            if (item.Tag is Action action) native.Click += (_, _) => action();
            if (item.Items.Count > 0) native.Menu = ConvertToNativeMenuItems(item.Items);
            result.Items.Add(native);
        }
        return result;
    }

    private NativeMenu ConvertToNativeMenuItems(IEnumerable items)
    {
        var result = new NativeMenu();
        foreach (var entry in items)
        {
            if (entry is Separator)
            {
                result.Items.Add(new NativeMenuItemSeparator());
                continue;
            }
            if (entry is not MenuItem item) continue;
            var native = new NativeMenuItem();
            ObserveNativeMenuItem(item, native);
            if (item.Tag is Action action) native.Click += (_, _) => action();
            if (item.Items.Count > 0) native.Menu = ConvertToNativeMenuItems(item.Items);
            result.Items.Add(native);
        }
        return result;
    }

    private void ObserveNativeMenuItem(MenuItem source, NativeMenuItem native)
    {
        void Synchronize()
        {
            native.Header = source.Header?.ToString() ?? "";
            native.IsEnabled = source.IsEnabled;
            native.Gesture = NativeGestureFor(native.Header);
        }

        Synchronize();
        EventHandler<Avalonia.AvaloniaPropertyChangedEventArgs> handler = (_, _) => Synchronize();
        source.PropertyChanged += handler;
        _nativeMenuObservers.Add((source, handler));
        _nativeMenuSynchronizers.Add(Synchronize);
    }

    private void ClearNativeMenuObservers()
    {
        foreach (var (source, handler) in _nativeMenuObservers)
            source.PropertyChanged -= handler;
        _nativeMenuObservers.Clear();
        _nativeMenuSynchronizers.Clear();
    }

    private KeyGesture? NativeGestureFor(string header)
    {
        var chord = header switch
        {
            "Cerrar ventana" => "Meta+W",
            "Minimizar" => "Meta+M",
            "Alternar pantalla completa" => "Meta+Control+F",
            "Añadir carpeta…" => "Meta+O",
            "Ir a la carpeta…" => _config.ShortcutGo,
            "Actualizar índice" => "Meta+R",
            "Nueva nota en Inbox…" => "Meta+Shift+N",
            "Audio…" => "Meta+Shift+A",
            "Manual de Scrinium" => "F1",
            "Ajustes…" => "Meta+OemComma",
            "Cortar" => "Meta+X",
            "Copiar" => "Meta+C",
            "Pegar" => "Meta+V",
            "Mover selección a…" => _config.ShortcutMove,
            "Copiar selección a…" => _config.ShortcutCopy,
            "Deshacer última operación" => _config.ShortcutUndo,
            _ => null,
        };
        try { return chord is null ? null : KeyGesture.Parse(chord); }
        catch { return null; }
    }

    private static bool MatchesShortcut(KeyEventArgs e, string value)
    {
        try
        {
            var gesture = KeyGesture.Parse(value);
            return e.Key == gesture.Key && e.KeyModifiers == gesture.KeyModifiers;
        }
        catch { return false; }
    }

    internal static bool IsInboxNavigationShortcut(Key key, KeyModifiers modifiers, bool textInputFocused) =>
        !textInputFocused && key == Key.I && modifiers == (KeyModifiers.Meta | KeyModifiers.Shift);

    internal void OpenGeneralSettingsFromNativeMenu() => _ = ConfigureGeneralSettingsAsync();

    /// <summary>
    /// Updates the shortcuts of the menu bar in place. Replacing the menu of the window with a new one makes Avalonia fail («The menu being updated does
    /// not match») once the bar is exported, so the existing items read their gestures again.
    /// </summary>
    private void RefreshNativeMenuShortcuts()
    {
        if (!OperatingSystem.IsMacOS()) return;
        foreach (var synchronize in _nativeMenuSynchronizers) synchronize();
    }

    private void UpdateShortcutTooltips()
    {
        static string MacKeys(string value) => value.Replace("Meta", "⌘", StringComparison.Ordinal)
            .Replace("Shift", "⇧", StringComparison.Ordinal).Replace("Alt", "⌥", StringComparison.Ordinal)
            .Replace("Control", "⌃", StringComparison.Ordinal).Replace("+", "");
        ToolTip.SetTip(_moveToFolderButton, $"Mover selección a una carpeta ({MacKeys(_config.ShortcutMove)})");
        ToolTip.SetTip(_copyToFolderButton, $"Copiar selección a una carpeta ({MacKeys(_config.ShortcutCopy)})");
        ToolTip.SetTip(_undoTransferButton, $"Deshacer la última operación ({MacKeys(_config.ShortcutUndo)})");
    }
    internal void OpenAudioWindowFromNativeMenu() => OpenAudioWindow();
}
