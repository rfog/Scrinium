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
    private async Task TransferSelectedToFolderAsync(bool move)
    {
        var sources = GetSelectedCopyPaths();
        if (sources.Count == 0 || sources.Any(source => !CanTransferPath(source))) return;

        // Keep the focused row before the folder picker and transfer refresh the list.
        // After a move, the row that followed the moved block should become selected.
        var advanceFocusIndex = move && _items.ItemsSource is IEnumerable<FileEntry> ? _items.SelectedIndex : -1;
        var searchResults = _items.ItemsSource is IEnumerable<SearchHit>;
        var searchFocusIndex = searchResults ? _items.SelectedIndex : -1;

        var suggestions = await SuggestTransferFoldersAsync(sources);
        var title = move ? "Mover elementos" : "Copiar elementos";
        var targetRoot = await new DestinationFolderDialog(suggestions, _config.FavoriteFolders, _config.RecentFolders, title,
                _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory), ToggleFavoritePath)
            .ShowDialog<string?>(this);
        if (targetRoot is null) return;
        var movedCount = await TransferPathsToFolderAsync(sources, targetRoot, move, preserveSearchResults: searchResults);
        if (move && movedCount > 0 && advanceFocusIndex >= 0 && _items.ItemsSource is IEnumerable<FileEntry>)
        {
            var itemCountAfter = _items.ItemCount;
            var nextIndex = ResolveMoveAdvanceIndex(advanceFocusIndex, itemCountAfter, movedCount);
            if (nextIndex >= 0) _items.SelectedIndex = nextIndex;
        }
        else if (move && movedCount > 0 && searchResults && _items.ItemsSource is IEnumerable<SearchHit> hits)
        {
            var nextIndex = ResolveNextAvailableSearchIndex(hits.Select(hit => hit.FullPath).ToArray(), searchFocusIndex,
                path => File.Exists(path));
            if (nextIndex >= 0) _items.SelectedIndex = nextIndex;
        }
    }

    internal static int ResolveMoveAdvanceIndex(int focusIndex, int itemCountAfter, int movedCount)
    {
        if (focusIndex < 0 || itemCountAfter <= 0 || movedCount <= 0) return -1;
        return Math.Clamp(focusIndex - (movedCount - 1), 0, itemCountAfter - 1);
    }

    internal static int ResolveNextAvailableSearchIndex(IReadOnlyList<string> paths, int currentIndex, Func<string, bool> exists)
    {
        if (paths.Count == 0 || currentIndex < 0) return -1;
        for (var index = currentIndex + 1; index < paths.Count; index++)
            if (exists(paths[index])) return index;
        for (var index = Math.Min(currentIndex - 1, paths.Count - 1); index >= 0; index--)
            if (exists(paths[index])) return index;
        return -1;
    }

    private async Task<int> TransferPathsToFolderAsync(IReadOnlyList<string> sources, string targetRoot, bool move, bool preserveSearchResults = false)
    {
        var previousSearchHits = preserveSearchResults ? (_items.ItemsSource as IEnumerable<SearchHit>)?.ToArray() : null;
        var previousSearchSelection = _items.SelectedIndex;
        if (sources.Count == 0 || sources.Any(source => !CanTransferPath(source)) || !Directory.Exists(targetRoot) ||
            !(_config.Bases.Any(baseDefinition => IsWithinRoot(targetRoot, baseDefinition.BaseRoot)) || IsWithinRoot(targetRoot, _inboxDirectory))) return 0;
        if (new DirectoryInfo(targetRoot).LinkTarget is not null || ContainsDirectorySymlink(targetRoot, Path.GetPathRoot(Path.GetFullPath(targetRoot))!))
        {
            _status.Text = "El destino no puede atravesar enlaces simbólicos.";
            return 0;
        }

        if (sources.Any(source => Directory.Exists(source) && IsWithinRoot(targetRoot, source)))
        {
            _status.Text = "No se puede transferir una carpeta dentro de sí misma.";
            return 0;
        }
        if (sources.Any(source => PathsEqual(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source))!, targetRoot)))
        {
            _status.Text = "El destino ya es la carpeta actual de uno de los elementos seleccionados.";
            return 0;
        }

        RememberDestination(targetRoot);
        if (move && previousSearchHits is null) RememberEntryAfter(sources);

        var completed = new List<string>();
        var errors = new List<string>();
        var movedItems = new List<(string Source, string Destination)>();
        var copiedItems = new List<(string Source, string Destination)>();
        var skippedLinks = 0;
        _status.Text = $"{(move ? "Moviendo" : "Copiando")} {sources.Count} elemento(s)…";
        foreach (var source in sources)
        {
            try
            {
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("No se transfieren enlaces simbólicos.");
                if (move)
                {
                    var destination = await Task.Run(() => ManagedFileTransferService.MoveToFolderWithReadPolicy(
                        source, targetRoot, CanCopyManagedSource));
                    movedItems.Add((source, destination));
                    completed.Add(Path.GetFileName(destination));
                }
                else
                {
                    var copyBatch = await Task.Run(() =>
                    {
                        var itemCopies = new List<(string Source, string Destination)>();
                        var result = InboxImportService.CopyToFolderWithReadPolicy(new[] { source }, targetRoot, itemCopies, CanCopyManagedSource);
                        return (Result: result, Copies: itemCopies);
                    });
                    var copyResult = copyBatch.Result;
                    if (copyResult.Copied != 1) throw new IOException(string.Join("; ", copyResult.Errors));
                    copiedItems.AddRange(copyBatch.Copies);
                    completed.Add(Path.GetFileName(Path.TrimEndingDirectorySeparator(source)));
                    skippedLinks += copyResult.SkippedLinks;
                }
            }
            catch (Exception ex) { errors.Add($"{Path.GetFileName(source)}: {ex.Message}"); }
        }
        if (move) { PushMoveHistoryBatch(movedItems); NotePathsMoved(movedItems); }
        _undoTransferButton.IsEnabled = _moveHistory.Count > 0;
        if (move) await RefreshIndexesForPathsAsync(sources.Append(targetRoot));
        else
        {
            PushCopyHistoryBatch(copiedItems);
            await RefreshIndexesForPathsAsync(new[] { targetRoot });
        }
        RefreshTree();
        if (previousSearchHits is not null)
        {
            _items.ItemsSource = previousSearchHits;
            _location.Text = "Resultados de búsqueda";
            if (!move && previousSearchSelection >= 0 && previousSearchSelection < previousSearchHits.Length)
                _items.SelectedIndex = previousSearchSelection;
        }
        else ShowCurrentFolder();
        _status.Text = $"{(move ? "Movidos" : "Copiados")} {completed.Count} de {sources.Count} elementos a {targetRoot}." +
                       (move ? " Deshacer revierte esta tanda completa." : " El original no se modificó.") +
                       (skippedLinks > 0 ? $" Se omitieron {skippedLinks} enlaces simbólicos." : "") +
                       (errors.Count > 0 ? " Errores: " + string.Join("; ", errors) : "");
        return completed.Count;
    }

    private async Task<IReadOnlyList<FolderSuggestion>> SuggestTransferFoldersAsync(IReadOnlyList<string> sources)
    {
        if (!_config.SuggestFolders) return Array.Empty<FolderSuggestion>();
        try
        {
            var targets = _config.Bases
                .Where(definition => !IsWithinRoot(definition.BaseRoot, _inboxDirectory))
                .Select(definition => new SearchTarget(definition.Name, GetIndexDirectory(definition), definition.BaseRoot))
                .ToArray();
            if (targets.Length == 0) return Array.Empty<FolderSuggestion>();
            var excludeFiles = new HashSet<string>(sources.Select(Path.GetFullPath), PathSemantics.Comparer);
            var excludeFolders = new HashSet<string>(sources.Select(path => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)))
                .Where(path => path is not null).Cast<string>().Append(_inboxDirectory), PathSemantics.Comparer);
            var similarity = new SimilarityService();
            var merged = new Dictionary<string, FolderSuggestion>(PathSemantics.Comparer);
            foreach (var source in sources.Take(3))
            {
                var text = await ExtractSuggestionTextAsync(source);
                var found = await similarity.SuggestAsync(targets, text, Path.GetFileName(Path.TrimEndingDirectorySeparator(source)),
                    excludeFiles, excludeFolders, 6);
                foreach (var suggestion in found)
                {
                    if (!merged.TryGetValue(suggestion.Folder, out var total))
                        merged[suggestion.Folder] = total = new FolderSuggestion { Folder = suggestion.Folder };
                    total.Score += suggestion.Score;
                    total.Count += suggestion.Count;
                    foreach (var example in suggestion.Examples)
                        if (total.Examples.Count < 3 && !total.Examples.Contains(example, StringComparer.OrdinalIgnoreCase)) total.Examples.Add(example);
                }
            }
            return merged.Values.OrderByDescending(suggestion => suggestion.Score).Take(6).ToArray();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("No se pudieron calcular destinos recomendados: " + ex.Message);
            return Array.Empty<FolderSuggestion>();
        }
    }

    private void RememberDestination(string path)
    {
        var fullPath = Path.GetFullPath(path);
        _config.RecentFolders ??= new List<string>();
        _config.RecentFolders.RemoveAll(folder => !Directory.Exists(folder) || PathsEqual(folder, fullPath));
        _config.RecentFolders.Insert(0, fullPath);
        if (_config.RecentFolders.Count > 8) _config.RecentFolders.RemoveRange(8, _config.RecentFolders.Count - 8);
        SaveConfig(synchronizeSharedProfile: false);
    }

    private async Task<string> ExtractSuggestionTextAsync(string path)
    {
        try
        {
            var definition = GetSearchIndexDefinitions().Where(item => IsWithinRoot(path, item.BaseRoot))
                .OrderByDescending(item => Path.GetFullPath(item.BaseRoot).Length).FirstOrDefault();
            if (definition is not null)
            {
                var read = await ReadIndexedDocumentAsync(definition, path, CancellationToken.None);
                if (!string.IsNullOrWhiteSpace(read.Content)) return read.Content;
                if (!read.MayReadSource) return "";
            }
            if (Directory.Exists(path) || new FileInfo(path).Length > 60L * 1024 * 1024) return "";
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return "";
            return await Task.Run(() => ReadManagedSourceWithPolicy(path,
                () => _extractors.TryGet(Path.GetExtension(path), out var extractor) ? extractor.ExtractFile(path) : ""));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"No se pudo extraer texto para sugerir carpeta ({Path.GetFileName(path)}): {ex.Message}");
            return "";
        }
    }

    private async Task MoveSelectedToInboxAsync()
    {
        var sources = GetSelectedCopyPaths();
        if (sources.Count == 0 || sources.Any(source =>
                (!File.Exists(source) && !Directory.Exists(source)) ||
                !_config.Bases.Any(baseDefinition => IsWithinRoot(source, baseDefinition.BaseRoot)))) return;

        var searchHits = (_items.ItemsSource as IEnumerable<SearchHit>)?.ToArray();
        var searchFocusIndex = _items.SelectedIndex;
        if (searchHits is null) RememberEntryAfter(sources);

        var moved = new List<string>();
        var errors = new List<string>();
        var movedItems = new List<(string Source, string Destination)>();
        foreach (var source in sources)
        {
            try
            {
                var destination = await Task.Run(() => ManagedFileTransferService.MoveToFolderWithReadPolicy(
                    source, _inboxDirectory, CanCopyManagedSource));
                movedItems.Add((source, destination));
                moved.Add(Path.GetFileName(destination));
            }
            catch (Exception ex) { errors.Add($"{Path.GetFileName(source)}: {ex.Message}"); }
        }
        PushMoveHistoryBatch(movedItems);
        _undoTransferButton.IsEnabled = _moveHistory.Count > 0;
        await RefreshIndexesForPathsAsync(sources.Append(_inboxDirectory));
        RefreshTree();
        if (searchHits is not null)
        {
            _items.ItemsSource = searchHits;
            _location.Text = "Resultados de búsqueda";
            if (moved.Count > 0)
            {
                var nextIndex = ResolveNextAvailableSearchIndex(searchHits.Select(hit => hit.FullPath).ToArray(), searchFocusIndex,
                    path => File.Exists(path));
                if (nextIndex >= 0) _items.SelectedIndex = nextIndex;
            }
            else if (searchFocusIndex >= 0 && searchFocusIndex < searchHits.Length) _items.SelectedIndex = searchFocusIndex;
        }
        else ShowCurrentFolder();
        _status.Text = $"Movidos {moved.Count} de {sources.Count} elementos a Inbox. Deshacer revierte esta tanda completa." +
                       (errors.Count > 0 ? " Errores: " + string.Join("; ", errors) : "");
    }
}
