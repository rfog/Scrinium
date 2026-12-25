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
    private void ToggleAlwaysOnTop()
    {
        var previous = Topmost;
        Topmost = !previous;
        _config.AlwaysOnTop = Topmost;
        try { SaveConfig(synchronizeSharedProfile: false); }
        catch (Exception ex)
        {
            Topmost = previous;
            _config.AlwaysOnTop = previous;
            _status.Text = "No se pudo guardar el ajuste de ventana flotante: " + ex.Message;
            return;
        }
        _status.Text = Topmost ? "La ventana permanecerá encima de las demás." : "La ventana vuelve al orden normal de escritorio.";
    }

    private void HandleGlobalHotKey(MacHotKeyAction action)
    {
        switch (action)
        {
            case MacHotKeyAction.ToggleWindow:
                var shouldHide = MacWindowTogglePolicy.ShouldHide(IsVisible, IsActive, WindowState == WindowState.Minimized);
                MacAppLog.Info($"Atajo global: {(shouldHide ? "ocultar" : "mostrar y activar")} ventana (visible={IsVisible}, activa={IsActive}, minimizada={WindowState == WindowState.Minimized}).");
                if (shouldHide) Hide();
                else BringToFront();
                break;
            case MacHotKeyAction.QuickCapture:
                _ = CaptureSelectionAsync(announceWhenHidden: true);
                break;
            case MacHotKeyAction.Screenshot:
                StartScreenCapture(announceWhenHidden: true);
                break;
            case MacHotKeyAction.OpenFinder:
                MacFinderWindow.OpenNew();
                break;
        }
    }

    internal void BringToFront()
    {
        MacAppLog.Info($"Mostrar ventana (visible={IsVisible}, minimizada={WindowState == WindowState.Minimized}).");
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
}
