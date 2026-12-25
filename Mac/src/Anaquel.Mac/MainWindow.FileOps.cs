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
    private void OpenSelectedEntry()
    {
        switch (_items.SelectedItem)
        {
            case FileEntry { IsDirectory: true } directory:
                var location = ResolveFolderLocation(directory.FullPath, _config.Bases, _inboxDirectory);
                if (!location.IsAllowed)
                {
                    _status.Text = "La carpeta no pertenece a una base configurada ni al Inbox local.";
                    break;
                }
                SetCurrentFolder(directory.FullPath, location.Definition, recordHistory: true);
                break;
            case FileEntry { IsDirectory: false }:
            case SearchHit:
                _ = OpenSelectedFileAsync();
                break;
            case DevonthinkItem record:
                OpenDevonthinkItem(record);
                break;
        }
    }

    private string? GetSelectedFilePath() => _items.SelectedItem switch
    {
        FileEntry { IsDirectory: false } file => file.FullPath,
        SearchHit hit => hit.FullPath,
        _ => null,
    };

    private static string? PathForListItem(object? item) => item switch
    {
        FileEntry file => file.FullPath,
        SearchHit hit => hit.FullPath,
        _ => null,
    };

    private IReadOnlyList<string> GetSelectedCopyPaths() => FilterAvailableSelectionPaths((_items.SelectedItems is { } selectedItems
            ? selectedItems.Cast<object>()
            : Enumerable.Empty<object>())
        .Select(item => item switch
        {
            FileEntry file => file.FullPath,
            SearchHit hit => hit.FullPath,
            _ => null,
        })
        .ToArray(), path => File.Exists(path) || Directory.Exists(path));

    internal static IReadOnlyList<string> FilterAvailableSelectionPaths(IEnumerable<string?> candidates, Func<string, bool> exists) =>
        candidates.Where(path => !string.IsNullOrWhiteSpace(path) && exists(path))
            .Cast<string>()
            .Distinct(PathComparer())
            .ToArray();

    private bool CanTransferPath(string path) =>
        (File.Exists(path) || Directory.Exists(path)) &&
        (_config.Bases.Any(baseDefinition => IsWithinRoot(path, baseDefinition.BaseRoot)) || IsWithinRoot(path, _inboxDirectory));

    private bool CanCreatePdfFromPath(string path)
    {
        if (!File.Exists(path) || !CanTransferPath(path)) return false;
        return MacPdfSourcePolicy.CanRead(path, _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory));
    }

    internal static string[] SelectEligibleDocumentPaths(IEnumerable<string> paths, Func<string, bool> isEligible) =>
        paths.Where(isEligible).ToArray();

    internal static bool ShouldUseCurrentFolderForOcrPdf(bool fileListVisible, int selectedCount, string? currentFolder,
        Func<string, bool> canNavigate) =>
        fileListVisible && selectedCount == 0 && !string.IsNullOrWhiteSpace(currentFolder) && canNavigate(currentFolder);

    private void RevealSelectedInFinder()
    {
        var path = GetSelectedCopyPaths().FirstOrDefault();
        if (path is null || (!File.Exists(path) && !Directory.Exists(path))) return;
        try
        {
            Process.Start(MacFinderService.CreateRevealStartInfo(path));
            _status.Text = "Elemento seleccionado en Finder. Scrinium no ha modificado el original.";
        }
        catch (Exception ex) { _status.Text = "No se pudo mostrar el elemento en Finder: " + ex.Message; }
    }

    private void RevealCurrentFolderInFinder()
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath)) return;
        try
        {
            Process.Start(MacFinderService.CreateRevealStartInfo(_currentFolderPath));
            _status.Text = "Carpeta actual mostrada en Finder.";
        }
        catch (Exception ex) { _status.Text = "No se pudo mostrar la carpeta en Finder: " + ex.Message; }
    }

    private async Task OpenSelectedFileAsync()
    {
        var path = GetSelectedFilePath();
        if (path is null || !File.Exists(path)) return;
        try
        {
            if (!await CanReadManagedSourceAsync(path)) return;
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(path);
            Process.Start(start);
            _status.Text = "Archivo abierto con la aplicación predeterminada. Scrinium no ha modificado el original.";
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir el archivo: " + ex.Message; }
    }

    private Task TrashSelectionAsync() => TrashManagedPathsAsync(GetSelectedCopyPaths());

    private async Task TrashManagedPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            _status.Text = "Selecciona uno o varios elementos de una base o del Inbox para enviarlos a la Papelera.";
            return;
        }

        var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).ToArray();
        IReadOnlyList<string> prepared;
        try { prepared = InboxTrashService.PrepareManagedTrashPaths(paths, roots); }
        catch (Exception ex) { _status.Text = "No se pudo enviar la selección a la Papelera: " + ex.Message; return; }
        if (prepared.Count == 0) return;
        if (await new TrashConfirmationDialog(prepared.Count).ShowDialog<bool>(this) != true) return;
        RememberEntryAfter(prepared);
        try
        {
            await InboxTrashService.TrashManagedPathsAsync(prepared, roots);
            NotePathsMoved(prepared.Select(path => (path, path)));
            ShowCurrentFolder();
            await RefreshIndexesForPathsAsync(prepared);
            _status.Text = prepared.Count == 1
                ? "Elemento movido a la Papelera de Finder."
                : $"{prepared.Count} elementos movidos a la Papelera de Finder.";
        }
        catch (TrashBatchException ex)
        {
            ShowCurrentFolder();
            if (ex.CompletedCount > 0)
            {
                NotePathsMoved(prepared.Take(ex.CompletedCount).Select(path => (path, path)));
                await RefreshIndexesForPathsAsync(prepared.Take(ex.CompletedCount));
            }
            _status.Text = ex.CompletedCount == 0
                ? "No se pudo mover ningún elemento a la Papelera: " + ex.Message
                : $"Finder movió {ex.CompletedCount} de {ex.TotalCount} elementos; la operación se detuvo en {Path.GetFileName(ex.FailedPath)}. La lista se actualizó. {ex.Message}";
        }
        catch (Exception ex) { _status.Text = "No se pudo completar el movimiento a la Papelera de Finder: " + ex.Message; }
    }

    private async Task RenameManagedItemAsync()
    {
        var paths = GetSelectedCopyPaths();
        if (paths.Count != 1)
        {
            _status.Text = "Selecciona un único archivo o carpeta de una base o del Inbox.";
            return;
        }
        var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).ToArray();
        var source = Path.GetFullPath(paths[0]);
        try
        {
            if (InboxTrashService.PrepareManagedTrashPaths(new[] { source }, roots).Count != 1)
            { _status.Text = "El elemento ya no está disponible o es una raíz protegida."; return; }
        }
        catch (Exception ex) { _status.Text = "No se puede renombrar este elemento: " + ex.Message; return; }
        if (HasPendingMoveFor(source))
        {
            _status.Text = "Deshaz primero el movimiento pendiente antes de renombrar este elemento.";
            return;
        }

        var currentName = Path.GetFileName(source);
        var requested = await new TextPromptDialog("Cambiar nombre", "Nuevo nombre de archivo o carpeta", currentName,
            TextPromptDialog.NameSelection(currentName, Directory.Exists(source))).ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(requested)) return;
        try
        {
            var destination = ManagedItemService.Rename(source, requested, roots);
            if (string.Equals(source, destination, StringComparison.Ordinal)) return;
            await CompleteManagedRenameAsync(source, destination, "Renombrado");
        }
        catch (Exception ex) { _status.Text = "No se pudo cambiar el nombre: " + ex.Message; }
    }

    private async Task RenameInboxItemFromPreviewSelectionAsync(string? selectedText)
    {
        var paths = GetSelectedCopyPaths();
        if (paths.Count != 1)
        {
            _status.Text = "Selecciona un único elemento de una base o del Inbox y texto en la vista previa.";
            return;
        }

        var source = Path.GetFullPath(paths[0]);
        var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).ToArray();
        try
        {
            if (InboxTrashService.PrepareManagedTrashPaths(new[] { source }, roots).Count != 1)
            { _status.Text = "El elemento ya no está disponible o es una raíz protegida."; return; }
        }
        catch (Exception ex) { _status.Text = "No se puede renombrar este elemento: " + ex.Message; return; }
        if (HasPendingMoveFor(source))
        {
            _status.Text = "Deshaz primero el movimiento pendiente antes de renombrar este elemento.";
            return;
        }

        var name = SanitizeNameFromPreviewSelection(selectedText);
        if (name.Length == 0) { _status.Text = "Selecciona texto válido en la vista previa."; return; }
        var extension = Directory.Exists(source) ? "" : Path.GetExtension(source);
        if (extension.Length > 0 && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            name = name[..^extension.Length];
        if (name.Length == 0) { _status.Text = "El texto seleccionado no produce un nombre válido."; return; }

        try
        {
            var destination = ManagedItemService.Rename(source, name + extension, roots);
            if (string.Equals(source, destination, StringComparison.Ordinal)) return;
            await CompleteManagedRenameAsync(source, destination, "Renombrado desde el texto seleccionado");
        }
        catch (Exception ex) { _status.Text = "No se pudo cambiar el nombre: " + ex.Message; }
    }

    private bool HasPendingMoveFor(string source) =>
        _moveHistory.Any(move => move.Items.Any(item => move.IsCopy
            ? PathEqualsOrWithin(source, item.Destination) || PathEqualsOrWithin(item.Destination, source)
            : PathEqualsOrWithin(source, item.Source) || PathEqualsOrWithin(item.Source, source) ||
              PathEqualsOrWithin(source, item.Destination) || PathEqualsOrWithin(item.Destination, source)));

    private async Task CompleteManagedRenameAsync(string source, string destination, string description)
    {
        var previousFolder = _currentFolderPath;
        var previousDefinition = _currentDefinition;
        if (Directory.Exists(destination))
        {
            for (var i = 0; i < _config.FavoriteFolders.Count; i++)
                if (IsWithinRoot(_config.FavoriteFolders[i], source))
                    _config.FavoriteFolders[i] = RemapPathWithin(source, destination, _config.FavoriteFolders[i]);
            foreach (var search in _config.SavedSearches)
                if (!string.IsNullOrWhiteSpace(search.FolderPath) && IsWithinRoot(search.FolderPath, source))
                    search.FolderPath = RemapPathWithin(source, destination, search.FolderPath);
            if (!string.IsNullOrWhiteSpace(previousFolder) && IsWithinRoot(previousFolder, source))
                previousFolder = RemapPathWithin(source, destination, previousFolder);
        }
        SaveConfig();
        NotePathsMoved(new[] { (source, destination) });
        RefreshTree();
        RebuildFavoritesTree();
        RebuildSavedSearchTree();
        if (!string.IsNullOrWhiteSpace(previousFolder) && Directory.Exists(previousFolder))
            SetCurrentFolder(previousFolder, previousDefinition, recordHistory: false);
        await RefreshIndexesForPathsAsync(new[] { source, destination });
        _status.Text = $"{description}: {Path.GetFileName(destination)}.";
    }

    internal static string SanitizeNameFromPreviewSelection(string? selectedText)
    {
        var name = System.Text.RegularExpressions.Regex.Replace(selectedText ?? "", @"\s+", " ");
        foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, ' ');
        name = System.Text.RegularExpressions.Regex.Replace(name, @" {2,}", " ").Trim().TrimEnd('.', ' ');
        if (name.Length > 150) name = name[..150].TrimEnd('.', ' ');
        return name;
    }

    private string? GetSelectedTreeFolderToTrash()
    {
        if (_tree.SelectedItem is not TreeViewItem { Tag: FolderTag folder })
            return null;
        var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory);
        return IsTrashableTreeFolderPath(folder.Path, roots) ? folder.Path : null;
    }

    internal static bool IsTrashableTreeFolderPath(string path, IEnumerable<string> roots) =>
        Directory.Exists(path) && roots.Any(root => !PathsEqual(path, root) && IsWithinRoot(path, root));

    internal static bool CanTrashManagedChildren(IReadOnlyList<string> paths, IReadOnlyList<string> roots, Func<string, bool> exists) =>
        paths.Count > 0 && paths.All(path => exists(path) &&
            roots.Any(root => IsWithinRoot(path, root) && !PathsEqual(path, root)));

    internal static bool CanRevealSelectedEntries(IReadOnlyList<string> paths, Func<string, bool> exists) =>
        paths.Any(exists);

    internal static bool CanRenameManagedChild(IReadOnlyList<string> paths, IReadOnlyList<string> roots,
        Func<string, bool> exists, Func<string, bool> hasPendingMove) =>
        paths.Count == 1 && CanTrashManagedChildren(paths, roots, exists) && !hasPendingMove(paths[0]);
}
