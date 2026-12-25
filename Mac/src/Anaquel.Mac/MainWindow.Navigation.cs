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
    private async Task GoToFolderAsync()
    {
        string? path;
        try
        {
            path = await new DestinationFolderDialog(Array.Empty<FolderSuggestion>(), _config.FavoriteFolders, _config.RecentFolders,
                    "Ir a una carpeta", _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory), ToggleFavoritePath)
                .ShowDialog<string?>(this);
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir el selector de carpetas: " + ex.Message; return; }
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        var definition = _config.Bases.Where(candidate => IsWithinRoot(path, candidate.BaseRoot))
            .OrderByDescending(candidate => Path.GetFullPath(candidate.BaseRoot).Length).FirstOrDefault();
        var inInbox = IsWithinRoot(path, _inboxDirectory);
        if (definition is null && !inInbox)
        {
            _status.Text = "Solo puedes navegar a una base configurada o al Inbox local.";
            return;
        }
        var allowedRoot = definition?.BaseRoot ?? _inboxDirectory;
        if (ContainsDirectorySymlink(path, allowedRoot))
        {
            _status.Text = "No se puede navegar por un enlace simbólico dentro de una base o del Inbox.";
            return;
        }
        path = Path.GetFullPath(path);
        SetCurrentFolder(path, definition, recordHistory: true);
        RememberDestination(path);
    }

    private void NavigateHistory(Stack<FolderLocation> source, Stack<FolderLocation> destination)
    {
        if (source.Count == 0) return;
        while (source.Count > 0)
        {
            var location = source.Pop();
            if (!IsLocationAvailable(location)) continue;
            if (CaptureCurrentLocation() is { } current && IsLocationAvailable(current) && !SameLocation(current, location))
                destination.Push(current);
            if (location.IsFavoritesRoot)
            {
                _folderListLoadCts?.Cancel();
                _currentFolderPath = null;
                _currentDefinition = null;
                SelectAndRevealTreeItem(_favoritesNode!);
                UpdateFavoriteButton();
                SetSearchScopeContext(null);
                UpdateNavigationButtons();
            }
            else SetCurrentFolder(location.Path!, location.Definition, recordHistory: false);
            return;
        }
        UpdateNavigationButtons();
        _status.Text = "Las carpetas del historial ya no están disponibles.";
    }

    private FolderLocation? CaptureCurrentLocation()
    {
        if (!string.IsNullOrWhiteSpace(_currentFolderPath))
            return new FolderLocation(_currentFolderPath, _currentDefinition);
        return _showingFavoritesRoot
            ? new FolderLocation(null, null, IsFavoritesRoot: true)
            : null;
    }

    private bool IsLocationAvailable(FolderLocation location) => location.IsFavoritesRoot
        ? _favoritesNode is not null
        : !string.IsNullOrWhiteSpace(location.Path) && CanNavigateToFolder(location.Path, location.Definition);

    private static bool SameLocation(FolderLocation first, FolderLocation second) =>
        first.IsFavoritesRoot == second.IsFavoritesRoot &&
        (first.IsFavoritesRoot || first.Definition == second.Definition && PathsEqual(first.Path!, second.Path!));

    private bool CanNavigateToFolder(string path, IndexDefinition? definition)
    {
        if (definition is not null && !_config.Bases.Contains(definition)) return false;
        var root = definition?.BaseRoot ?? _inboxDirectory;
        return IsSafeNavigableFolder(path, root);
    }

    internal static (bool IsAllowed, IndexDefinition? Definition) ResolveFolderLocation(string path,
        IEnumerable<IndexDefinition> bases, string inboxDirectory)
    {
        var definition = bases.Where(candidate => IsWithinRoot(path, candidate.BaseRoot))
            .OrderByDescending(candidate => Path.GetFullPath(candidate.BaseRoot).Length)
            .FirstOrDefault();
        return (definition is not null || IsWithinRoot(path, inboxDirectory), definition);
    }

    private static bool IsSafeNavigableFolder(string path, string root) =>
        Directory.Exists(path) && !ContainsDirectorySymlink(path, root);

    private static string? ClosestExistingFolder(string path, string root)
    {
        var candidate = Path.GetFullPath(path);
        while (IsWithinRoot(candidate, root))
        {
            if (IsSafeNavigableFolder(candidate, root)) return candidate;
            if (PathsEqual(candidate, root)) return null;
            var parent = Directory.GetParent(candidate)?.FullName;
            if (parent is null) return null;
            candidate = parent;
        }
        return null;
    }

    private void NavigateUp()
    {
        if (string.IsNullOrWhiteSpace(_currentFolderPath)) return;
        var root = _currentDefinition?.BaseRoot ?? _inboxDirectory;
        if (PathsEqual(_currentFolderPath, root)) return;
        var parent = Directory.GetParent(_currentFolderPath)?.FullName;
        if (parent is null || !IsWithinRoot(parent, root)) return;
        SetCurrentFolder(parent, _currentDefinition, recordHistory: true);
    }

    private void UpdateNavigationButtons()
    {
        _backButton.IsEnabled = _backHistory.Count > 0;
        _forwardButton.IsEnabled = _forwardHistory.Count > 0;
        if (string.IsNullOrWhiteSpace(_currentFolderPath)) { _upButton.IsEnabled = false; return; }
        var root = _currentDefinition?.BaseRoot ?? _inboxDirectory;
        _upButton.IsEnabled = !PathsEqual(_currentFolderPath, root) &&
                              IsWithinRoot(_currentFolderPath, root);
    }
}
