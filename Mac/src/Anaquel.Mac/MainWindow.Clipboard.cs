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
    private bool IsTextInputFocused(object? source)
    {
        if (FocusManager?.GetFocusedElement() is TextBox or ComboBox { IsEditable: true }) return true;
        if (source is not Avalonia.Visual visual) return false;
        return visual.FindAncestorOfType<TextBox>(includeSelf: true) is not null ||
               visual.FindAncestorOfType<ComboBox>(includeSelf: true) is { IsEditable: true };
    }

    private TextBox? GetFocusedTextBox() => FocusManager?.GetFocusedElement() as TextBox;

    private void CutFocusedTextOrFiles()
    {
        if (GetFocusedTextBox() is { } textBox) { textBox.Cut(); return; }
        _ = PutFilesOnClipboardAsync(move: true);
    }

    private void CopyFocusedTextOrFiles()
    {
        if (GetFocusedTextBox() is { } textBox) { textBox.Copy(); return; }
        _ = PutFilesOnClipboardAsync(move: false);
    }

    private void PasteFocusedTextOrFiles()
    {
        if (GetFocusedTextBox() is { } textBox) { textBox.Paste(); return; }
        _ = PasteFilesFromClipboardAsync();
    }

    private async Task PutFilesOnClipboardAsync(bool move)
    {
        var clipboard = Clipboard;
        if (clipboard is null) { _status.Text = "El portapapeles no está disponible."; return; }
        var paths = GetSelectedCopyPaths().Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        if (paths.Length == 0) { _status.Text = "Selecciona primero uno o más archivos o carpetas."; return; }
        if (paths.Any(path => !CanTransferPath(path)))
        { _status.Text = "El portapapeles solo admite elementos de una base o del Inbox."; return; }

        var storageItems = new List<IStorageItem>();
        var retained = false;
        try
        {
            var transfer = new DataTransfer();
            foreach (var path in paths)
            {
                var fullPath = Path.GetFullPath(path);
                IStorageItem? storageItem;
                if (Directory.Exists(fullPath)) storageItem = await StorageProvider.TryGetFolderFromPathAsync(new Uri(fullPath));
                else storageItem = await StorageProvider.TryGetFileFromPathAsync(new Uri(fullPath));
                if (storageItem is null) throw new IOException("Finder no pudo representar el elemento seleccionado: " + Path.GetFileName(path));
                storageItems.Add(storageItem);
                transfer.Add(DataTransferItem.CreateFile(storageItem));
            }
            var clipboardPaths = paths.Select(Path.GetFullPath).ToArray();
            await clipboard.SetDataAsync(transfer);
            _appFileClipboard = transfer;
            _appFileClipboardPaths = clipboardPaths;
            _appFileClipboardItems.Replace(storageItems);
            storageItems.Clear();
            retained = true;
            _appFileClipboardMove = move;
            _status.Text = $"{(move ? "Cortados" : "Copiados")} {paths.Length} elementos. Pégalos con ⌘V en la carpeta actual.";
        }
        catch (Exception ex) { _status.Text = "No se pudieron poner los elementos en el portapapeles: " + ex.Message; }
        finally { if (!retained) MacStorageItemPaths.DisposeAll(storageItems); }
    }

    private void ReleaseAppFileClipboardItems()
    {
        _appFileClipboardItems.Clear();
        _appFileClipboard = null;
        _appFileClipboardPaths = Array.Empty<string>();
        _appFileClipboardMove = false;
    }

    private async Task PasteFilesFromClipboardAsync()
    {
        var target = _currentFolderPath;
        if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target) ||
            !(_config.Bases.Any(definition => IsWithinRoot(target, definition.BaseRoot)) || IsWithinRoot(target, _inboxDirectory)))
        { _status.Text = "Abre primero una carpeta de una base o del Inbox."; return; }
        var clipboard = Clipboard;
        if (clipboard is null) { _status.Text = "El portapapeles no está disponible."; return; }

        try
        {
            var inProcess = await clipboard.TryGetInProcessDataAsync();
            if (_appFileClipboard is not null && ReferenceEquals(inProcess, _appFileClipboard))
            {
                var sources = _appFileClipboardPaths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
                if (sources.Length == 0) { _status.Text = "Los elementos del portapapeles ya no están disponibles."; return; }
                var movedCount = await TransferPathsToFolderAsync(sources, target, _appFileClipboardMove);
                if (_appFileClipboardMove && movedCount > 0)
                {
                    await clipboard.ClearAsync();
                    ReleaseAppFileClipboardItems();
                }
                return;
            }

            if (_appFileClipboard is not null) ReleaseAppFileClipboardItems();

            using var externalTransfer = await clipboard.TryGetDataAsync();
            if (externalTransfer is null) { _status.Text = "No hay archivos en el portapapeles."; return; }
            var storageItems = await externalTransfer.TryGetFilesAsync();
            if (storageItems is null) { _status.Text = "No hay archivos en el portapapeles."; return; }
            var paths = MacStorageItemPaths.GetLocalPathsAndDispose(storageItems);
            if (paths.Length == 0) { _status.Text = "El portapapeles no contiene archivos locales."; return; }
            var copiedItems = new List<(string Source, string Destination)>();
            var result = await Task.Run(() => InboxImportService.CopyToFolderWithReadPolicy(paths, target, copiedItems, CanCopyManagedSource));
            PushCopyHistoryBatch(copiedItems);
            _status.Text = $"Copiados {result.Copied} de {paths.Length} elementos a {target}." +
                (result.SkippedLinks > 0 ? $" Se omitieron {result.SkippedLinks} enlaces simbólicos." : "") +
                (result.Errors.Count > 0 ? " Errores: " + string.Join(" · ", result.Errors) : "");
            RefreshTree();
            ShowCurrentFolder();
            if (result.Copied > 0)
                await RefreshIndexesForPathsAsync(new[] { target });
        }
        catch (Exception ex) { _status.Text = "No se pudieron pegar los elementos: " + ex.Message; }
    }
}
