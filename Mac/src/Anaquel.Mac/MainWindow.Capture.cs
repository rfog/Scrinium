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
    private async Task CaptureSelectionAsync(bool announceWhenHidden = false)
    {
        if (!OperatingSystem.IsMacOS()) { _status.Text = "La captura rápida está disponible en macOS."; return; }
        if (_systemCaptureBusy) { _status.Text = "Ya hay una captura o lectura del portapapeles en curso."; return; }
        MacPasteboardSnapshot? pasteboardSnapshot = null;
        int? capturedGeneration = null;
        try
        {
            _systemCaptureBusy = true;
            _status.Text = "Capturando la selección de la aplicación activa…";
            pasteboardSnapshot = await _pasteboardSnapshotService.CaptureAsync(CancellationToken.None);
            var previousClipboard = await MacClipboardService.ReadTextAsync(CancellationToken.None);
            var previousImageHash = await ReadClipboardImageHashAsync();
            // Let Carbon's global shortcut finish before synthesizing ⌘C, so the
            // application receiving the copy command remains the foreground app.
            await MacAppleScriptService.RunSelectionCopyAsync();
            capturedGeneration = await _pasteboardSnapshotService.ReadChangeCountAsync(CancellationToken.None);
            var selectedText = await MacClipboardService.ReadTextAsync(CancellationToken.None);
            if (!MacSelectionCapturePolicy.HasNewText(previousClipboard, selectedText,
                    pasteboardSnapshot.ChangeCount, capturedGeneration.Value))
            {
                var clipboard = Clipboard;
                var bitmap = clipboard is null ? null : await clipboard.TryGetBitmapAsync();
                if (bitmap is null)
                {
                    await ReportCaptureResultAsync(null, "No se detectó una selección nueva de texto o imagen; no se guardó nada.", announceWhenHidden);
                    return;
                }
                using (bitmap)
                {
                    MacClipboardService.ValidateImageDimensions(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                    var imageHash = await GetClipboardImageHashAsync(bitmap);
                    if (imageHash is null || string.Equals(previousImageHash, imageHash, StringComparison.Ordinal))
                    {
                        await ReportCaptureResultAsync(null, "La imagen del portapapeles no cambió; no se guardó nada.", announceWhenHidden);
                        return;
                    }
                    var imagePath = await MacClipboardService.SaveImageAsync(_inboxDirectory,
                        stream => bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions()), CancellationToken.None);
                    if (imagePath is null) return;
                    MirrorGeneratedFile(imagePath);
                    RefreshTree();
                    SetCurrentFolder(_inboxDirectory, null, recordHistory: true);
                    await ReportCaptureResultAsync(imagePath, "Imagen seleccionada guardada en Inbox: " + Path.GetFileName(imagePath), announceWhenHidden);
                }
                return;
            }
            var path = await MacClipboardService.SaveTextContentAsync(_inboxDirectory, selectedText, CancellationToken.None);
            if (path is null)
            {
                await ReportCaptureResultAsync(null, "No se encontró texto seleccionado. Comprueba que la app activa permite copiar texto.", announceWhenHidden);
                return;
            }
            MirrorGeneratedFile(path);
            RefreshTree();
            SetCurrentFolder(_inboxDirectory, null, recordHistory: true);
            await ReportCaptureResultAsync(path, "Selección guardada en Inbox: " + Path.GetFileName(path), announceWhenHidden);
        }
        catch (MacAutomationPermissionException ex)
        {
            MacAppLog.Warn("La captura rápida requiere autorización de Automatización para System Events: " + ex.Message);
            if (announceWhenHidden && !IsVisible)
            {
                await ReportCaptureResultAsync(null,
                    "macOS bloqueó la captura de selección. Abre Ajustes → Privacidad y seguridad → Automatización y permite a ScriniumMac controlar System Events.",
                    announceWhenHidden: true);
            }
            else
            {
                var openedSettings = await new MacAutomationPermissionDialog().ShowDialog<bool>(this);
                _status.Text = openedSettings
                    ? "Ajustes de Automatización abierto. Autoriza System Events y repite la captura de selección."
                    : "Captura cancelada: falta autorizar System Events en Automatización.";
            }
        }
        catch (Exception ex) { await ReportCaptureResultAsync(null, "No se pudo capturar la selección: " + ex.Message, announceWhenHidden); }
        finally
        {
            if (pasteboardSnapshot is not null)
            {
                try
                {
                    var expectedGeneration = capturedGeneration ?? pasteboardSnapshot.ChangeCount;
                    var restored = await _pasteboardSnapshotService.RestoreIfUnchangedAsync(
                        pasteboardSnapshot, expectedGeneration, CancellationToken.None);
                    if (!restored) MacAppLog.Info("La captura rápida conservó un portapapeles más reciente copiado durante la operación.");
                }
                catch (Exception ex)
                {
                    MacAppLog.Error("No se pudo restaurar el portapapeles después de la captura rápida: " + ex.Message);
                    _status.Text += " No se pudo restaurar el portapapeles.";
                }
            }
            _systemCaptureBusy = false;
        }
    }

    private async Task ReportCaptureResultAsync(string? path, string message, bool announceWhenHidden)
    {
        _status.Text = message;
        if (!MacCaptureNotificationPolicy.ShouldNotify(announceWhenHidden, IsVisible)) return;
        var error = await MacNotificationService.ShowAsync("Scrinium", path is null ? "Captura" : "Captura guardada", message);
        if (error is not null) MacAppLog.Warn("No se pudo notificar el resultado de la captura rápida: " + error);
    }

    private async Task<string?> ReadClipboardImageHashAsync()
    {
        var clipboard = Clipboard;
        if (clipboard is null) return null;
        try
        {
            var bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is null) return null;
            using (bitmap) return await GetClipboardImageHashAsync(bitmap);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or InvalidDataException or Avalonia.Data.DataValidationException)
        { return null; }
    }

    private static Task<string?> GetClipboardImageHashAsync(Avalonia.Media.Imaging.Bitmap bitmap)
    {
        MacClipboardService.ValidateImageDimensions(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        return Task.FromResult<string?>(MacClipboardService.HashPng(
            stream => bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions())));
    }

    private void StartScreenCapture(bool announceWhenHidden = false)
    {
        if (_systemCaptureBusy)
        {
            _status.Text = "Ya hay una captura o lectura del portapapeles en curso.";
            return;
        }
        _screenCaptureTask = CaptureScreenRegionAsync(announceWhenHidden);
    }

    private async Task CaptureScreenRegionAsync(bool announceWhenHidden = false)
    {
        if (_systemCaptureBusy) { _status.Text = "Ya hay una captura o lectura del portapapeles en curso."; return; }
        if (!OperatingSystem.IsMacOS())
        {
            _status.Text = "La captura de región está disponible en macOS.";
            return;
        }

        var cancellation = new CancellationTokenSource();
        _screenCaptureCancellation = cancellation;
        try
        {
            _systemCaptureBusy = true;
            SetBusy(true, "Selecciona una región de pantalla; pulsa Esc para cancelar…");
            var path = await MacScreenshotService.CaptureRegionAsync(_inboxDirectory, cancellation.Token);
            if (path is null)
            {
                await ReportCaptureResultAsync(null, "Captura cancelada; no se guardó ningún archivo.", announceWhenHidden);
                return;
            }
            MirrorGeneratedFile(path);
            RefreshTree();
            SetCurrentFolder(_inboxDirectory, null, recordHistory: true);
            await ReportCaptureResultAsync(path, "Captura guardada en Inbox: " + Path.GetFileName(path), announceWhenHidden);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            MacAppLog.Info("Captura de pantalla cancelada al cerrar Anaquel.");
        }
        catch (Exception ex) { await ReportCaptureResultAsync(null, "No se pudo capturar la pantalla: " + ex.Message, announceWhenHidden); }
        finally
        {
            if (ReferenceEquals(_screenCaptureCancellation, cancellation)) _screenCaptureCancellation = null;
            _systemCaptureBusy = false;
            SetBusy(false);
            cancellation.Dispose();
        }
    }

    private async Task SaveClipboardTextAsync()
    {
        if (_systemCaptureBusy) { _status.Text = "Ya hay una captura o lectura del portapapeles en curso."; return; }
        if (!OperatingSystem.IsMacOS())
        {
            _status.Text = "La lectura del portapapeles está disponible en macOS.";
            return;
        }

        try
        {
            _systemCaptureBusy = true;
            SetBusy(true, "Guardando el texto actual del portapapeles…");
            var path = await MacClipboardService.SaveTextAsync(_inboxDirectory, CancellationToken.None);
            if (path is null)
            {
                _status.Text = "El portapapeles no contiene texto.";
                return;
            }
            MirrorGeneratedFile(path);
            RefreshTree();
            SetCurrentFolder(_inboxDirectory, null, recordHistory: true);
            _status.Text = "Texto del portapapeles guardado en Inbox: " + Path.GetFileName(path);
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar el texto del portapapeles: " + ex.Message; }
        finally { _systemCaptureBusy = false; SetBusy(false); }
    }

    private async Task SaveClipboardImageAsync()
    {
        if (_systemCaptureBusy) { _status.Text = "Ya hay una captura o lectura del portapapeles en curso."; return; }
        if (!OperatingSystem.IsMacOS())
        {
            _status.Text = "La lectura de imágenes del portapapeles está disponible en macOS.";
            return;
        }

        try
        {
            _systemCaptureBusy = true;
            SetBusy(true, "Guardando la imagen actual del portapapeles…");
            var clipboard = Clipboard;
            if (clipboard is null) throw new InvalidOperationException("macOS no expone el portapapeles a esta ventana.");
            var bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is null)
            {
                _status.Text = "El portapapeles no contiene una imagen.";
                return;
            }
            string? path;
            using (bitmap)
            {
                MacClipboardService.ValidateImageDimensions(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                path = await MacClipboardService.SaveImageAsync(_inboxDirectory,
                    stream => bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions()), CancellationToken.None);
            }
            if (path is null) return;
            MirrorGeneratedFile(path);
            RefreshTree();
            SetCurrentFolder(_inboxDirectory, null, recordHistory: true);
            _status.Text = "Imagen del portapapeles guardada en Inbox: " + Path.GetFileName(path);
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar la imagen del portapapeles: " + ex.Message; }
        finally { _systemCaptureBusy = false; SetBusy(false); }
    }
}
