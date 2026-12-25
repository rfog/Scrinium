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
    private void OpenNameSearch()
    {
        if (_nameSearchWindow is { IsVisible: true }) { _nameSearchWindow.Activate(); return; }
        var window = new NameSearchWindow(_config.Bases.ToArray(), GetIndexDirectory, _inboxDirectory, path =>
        {
            if (!File.Exists(path)) throw new FileNotFoundException("El fichero ya no existe.", path);
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(path);
            Process.Start(start);
        });
        _nameSearchWindow = window;
        window.Closed += (_, _) =>
        {
            _nameSearchWindow = null;
            if (window.ChosenPath is { } selected) RevealIndexedFile(selected);
        };
        window.Show(this);
    }

    private void RevealIndexedFile(string path)
    {
        if (IsWithinRoot(path, _inboxDirectory))
        {
            var inboxFolder = Path.GetDirectoryName(path);
            if (inboxFolder is null || !Directory.Exists(inboxFolder))
            {
                _status.Text = "La carpeta del fichero elegido ya no existe en el Inbox.";
                return;
            }
            ShowInFolder(path, inboxFolder, null);
            return;
        }
        var definition = _config.Bases.Where(candidate => IsWithinRoot(path, candidate.BaseRoot))
            .OrderByDescending(candidate => candidate.BaseRoot.Length).FirstOrDefault();
        var folder = Path.GetDirectoryName(path);
        if (definition is null || folder is null || !Directory.Exists(folder))
        {
            _status.Text = "El fichero elegido ya no está dentro de una base disponible.";
            return;
        }
        ShowInFolder(path, folder, definition);
    }

    /// <summary>The list is read in the background: the entry is remembered, and selected when it arrives.</summary>
    private void ShowInFolder(string path, string folder, IndexDefinition? definition)
    {
        _items.SelectedItems?.Clear();
        _selectionBeingKept = Array.Empty<string>();
        _selectAfterRefreshPath = path;
        _selectAfterRefreshFolder = folder;
        _selectAfterRefreshUntil = DateTime.UtcNow.AddSeconds(30);
        SetCurrentFolder(folder, definition, recordHistory: true);
        if (!File.Exists(path) && !Directory.Exists(path)) _status.Text = "Carpeta abierta; el fichero elegido ya no existe.";
    }

    private async Task SearchAsync()
    {
        var query = _query.Text?.Trim();
        if (IsDevonthinkTreeSelected)
        {
            // A DEVONthink branch is selected: DEVONthink's own search, in what it shows; empty = back to its content
            if (string.IsNullOrEmpty(query))
            {
                if (_devonthinkListed is { } listed) await ListDevonthinkGroupAsync(listed);
                else if (_tree.SelectedItem is TreeViewItem node) await ShowDevonthinkTreeNodeAsync(node);
            }
            else await SearchDevonthinkAsync(query);
            return;
        }
        if (string.IsNullOrEmpty(query))
        {
            _searchCancellation?.Cancel();
            ShowCurrentFolder();
            return;
        }
        _folderListLoadCts?.Cancel();
        _hasSearchOrigin = false;
        _returnToSearchResultsButton.IsEnabled = false;
        IndexDefinition? scopedDefinition;
        string folderPrefix;
        SelectionScope? selection = null;
        if (_scopeSearch.SelectedIndex == ScopeSelection)
        {
            // Just the files and folders selected (in the list, or among the results when those are showing); they must lie in one base
            var problem = "";
            selection = _pendingSelectionScope ?? ResolveSelectionScope(GetSelectedCopyPaths(), GetSearchIndexDefinitions(), SearchDefinitionForCurrentFolder(), out problem);
            _pendingSelectionScope = null;
            if (selection is null)
            {
                _status.Text = problem;
                return;
            }
            (scopedDefinition, folderPrefix) = (selection.Definition, "");
        }
        else (scopedDefinition, folderPrefix) = ResolveSearchScope(_scopeSearch.SelectedIndex, SearchDefinitionForCurrentFolder(), _currentFolderPath);
        // With a group open and no base, «esta base» and «esta carpeta» can only mean the group
        var scopedGroup = _scopeSearch.SelectedIndex == ScopeGroup || scopedDefinition is null && _openGroup is not null && _scopeSearch.SelectedIndex != ScopeAll ? CurrentGroup : null;
        if (scopedGroup is null && _scopeSearch.SelectedIndex == ScopeGroup)
        {
            _items.ItemsSource = Array.Empty<object>(); // the results of another search would look like this one's
            _status.Text = "La base abierta no está en ningún grupo: elige en el árbol un grupo, o una de sus bases, y busca otra vez.";
            return;
        }
        var definitions = scopedGroup is not null ? BasesOf(scopedGroup) : scopedDefinition is null ? GetSearchIndexDefinitions() : (IReadOnlyList<IndexDefinition>)new[] { scopedDefinition };
        var targets = definitions.Select(d => new SearchTarget(d.Name, GetIndexDirectory(d), d.BaseRoot))
            .Where(t => Directory.Exists(t.IndexDirectory)).ToList();
        if (targets.Count == 0)
        {
            _searchCancellation?.Cancel();
            _searchCancellation = null;
            SetBusy(false);
            ShowCurrentFolder();
            _status.Text = scopedGroup is not null ? $"Ninguna base del grupo «{scopedGroup.Name}» tiene índice todavía: créalo en «Administrar índices…»."
                : "No hay índices. Abre «Administrar índices…» para crear el índice del Inbox o de una base.";
            return;
        }

        var cancellation = new CancellationTokenSource();
        var previousSearch = _searchCancellation;
        _searchCancellation = cancellation;
        previousSearch?.Cancel();
        var cancellationToken = cancellation.Token;
        try
        {
            SetBusy(true, "Buscando…");
            var result = await _search.SearchAsync(targets, query, 300, cancellationToken, folderPrefix, selection?.Files!, selection?.Folders!);
            cancellationToken.ThrowIfCancellationRequested();
            _lastTargets = targets;
            _lastSearchTerms = result.HighlightTerms;
            _lastFolderPrefix = folderPrefix;
            _lastSelectionScope = selection;
            _items.ItemsSource = result.Hits;
            if (_askDocumentsMenuItem is not null) _askDocumentsMenuItem.IsEnabled = result.Hits.Count > 0;
            _markReadButton.IsEnabled = false;
            _removeFeedButton.IsEnabled = false;
            _removeBaseButton.IsEnabled = false;
            _editFeedButton.IsEnabled = false;
            _indexSettingsButton.IsEnabled = false;
            _updateIndexButton.IsEnabled = false;
            _rebuildIndexButton.IsEnabled = false;
            _location.Text = "Resultados de búsqueda";
            _preview.Text = "Selecciona un resultado para ver el contenido indexado.";
            SetPreviewMatches(null);
            var scopeLabel = selection is not null
                ? $"en lo seleccionado ({selection.Count} {(selection.Count == 1 ? "elemento" : "elementos")}) de «{selection.Definition.Name}»"
                : scopedGroup is not null
                ? $"en el grupo «{scopedGroup.Name}»"
                : scopedDefinition is null
                ? "en todas las bases"
                : string.IsNullOrWhiteSpace(folderPrefix)
                    ? $"en la base «{scopedDefinition.Name}»"
                    : $"en la carpeta «{folderPrefix}» de «{scopedDefinition.Name}»";
            _status.Text = $"{result.TotalHits} resultados para «{query}» {scopeLabel}. Las bases solo se leyeron.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(_searchCancellation, cancellation))
                _status.Text = "Falló la búsqueda: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
            {
                _searchCancellation = null;
                SetBusy(false);
            }
            cancellation.Dispose();
        }
    }

    private void ShowSearchHitPreview(string text)
    {
        var maximum = ExtractionLimits.PreviewChars;
        var truncated = text.Length > maximum;
        var bounded = truncated ? text[..maximum] : text;
        var readable = bounded.Replace(SearchHit.HighlightStart.ToString(), "", StringComparison.Ordinal)
            .Replace(SearchHit.HighlightEnd.ToString(), "", StringComparison.Ordinal);
        _preview.Text = readable + (truncated ? "\n\n[Vista previa truncada según el límite configurado.]" : "");
        IReadOnlyList<(int Offset, int Length)> matches = _lastSearchTerms.Count == 0
            ? Array.Empty<(int Offset, int Length)>()
            : TermMatcher.FindAll(readable, _lastSearchTerms);
        SetPreviewMatches(matches);
        JumpToFirstPreviewMatch();
    }

    private void SetPreviewMatches(IReadOnlyList<(int Offset, int Length)>? matches)
    {
        _previewMatches = matches ?? Array.Empty<(int Offset, int Length)>();
        _previewMatchIndex = -1;
        var show = _items.SelectedItem is SearchHit && _lastSearchTerms.Count > 0;
        _previousPreviewMatchButton.IsVisible = show;
        _nextPreviewMatchButton.IsVisible = show;
        _previewMatchCount.IsVisible = show;
        _previousPreviewMatchButton.IsEnabled = _previewMatches.Count > 0;
        _nextPreviewMatchButton.IsEnabled = _previewMatches.Count > 0;
        _previewMatchCount.Text = !show ? "" : _previewMatches.Count == 0
            ? "Sin coincidencias en el texto mostrado"
            : $"{_previewMatches.Count} {(_previewMatches.Count == 1 ? "coincidencia" : "coincidencias")} · F3 para recorrer";
    }

    private void StepPreviewMatch(int delta)
    {
        if (_previewMatches.Count == 0) return;
        _previewMatchIndex = _previewMatchIndex < 0
            ? (delta < 0 ? _previewMatches.Count - 1 : 0)
            : (_previewMatchIndex + delta + _previewMatches.Count) % _previewMatches.Count;
        ShowPreviewMatch();
        _preview.Focus();
    }

    private void ShowPreviewMatch()
    {
        var (offset, length) = _previewMatches[_previewMatchIndex];
        PreviewFindBar.ScrollToOffset(_preview, offset);
        _preview.SelectionStart = offset;
        _preview.SelectionEnd = offset + length;
        _previewMatchCount.Text = $"{_previewMatchIndex + 1} de {_previewMatches.Count}";
    }

    /// <summary>Like Windows, a result opens on its first match; the focus stays in the list so the arrows keep moving through the results.</summary>
    private void JumpToFirstPreviewMatch()
    {
        var version = Volatile.Read(ref _previewVersion);
        var matches = _previewMatches;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != Volatile.Read(ref _previewVersion) || !ReferenceEquals(matches, _previewMatches) || matches.Count == 0 ||
                !ReferenceEquals(_previewHost.Content, _preview)) return;
            _previewMatchIndex = 0;
            ShowPreviewMatch();
        }, DispatcherPriority.Background); // after the new text is laid out
    }

    private void GoToSelectedResultFolder()
    {
        if (_items.SelectedItem is not SearchHit hit) return;
        var inboxHit = IsWithinRoot(hit.FullPath, _inboxDirectory);
        var (definition, folder) = inboxHit
            ? ((IndexDefinition?)null, Path.GetDirectoryName(hit.FullPath))
            : ResolveSearchHitFolder(hit, _lastTargets, _config.Bases);
        if ((!inboxHit && definition is null) || folder is null || !Directory.Exists(folder))
        {
            _status.Text = "La carpeta de este resultado ya no está disponible en su base.";
            return;
        }

        if (!_hasSearchOrigin)
        {
            _searchOriginFolder = _currentFolderPath;
            _searchOriginDefinition = _currentDefinition;
            _searchOriginScope = _scopeSearch.SelectedIndex;
            _searchOriginGroup = _openGroup;
            _hasSearchOrigin = true;
        }
        SetCurrentFolder(folder, definition, recordHistory: true);
        _returnToSearchResultsButton.IsEnabled = true;
        _status.Text = $"Carpeta del resultado: {folder}. Usa «Volver a resultados» para recuperar la búsqueda.";
    }

    private static (IndexDefinition? Definition, string? Folder) ResolveSearchHitFolder(SearchHit hit,
        IReadOnlyList<SearchTarget> targets, IReadOnlyList<IndexDefinition> definitions)
    {
        var target = targets.FirstOrDefault(candidate => candidate.IndexName == hit.IndexName &&
            IsWithinRoot(hit.FullPath, candidate.ResolvedBaseRoot));
        if (target is null) return (null, null);
        var definition = definitions.FirstOrDefault(candidate => candidate.Name == target.IndexName &&
            PathsEqual(candidate.BaseRoot, target.ResolvedBaseRoot));
        var folder = Path.GetDirectoryName(hit.FullPath);
        if (definition is null || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) || !IsWithinRoot(folder, definition.BaseRoot))
            return (null, null);
        return (definition, folder);
    }

    private async Task ReturnToSearchResultsAsync()
    {
        if (!_hasSearchOrigin) return;
        var folder = _searchOriginFolder;
        var definition = _searchOriginDefinition;
        var scope = _searchOriginScope;
        var group = _searchOriginGroup;
        _hasSearchOrigin = false;
        _returnToSearchResultsButton.IsEnabled = false;
        if (folder is not null && Directory.Exists(folder))
            SetCurrentFolder(folder, definition, recordHistory: true);
        else if (definition is not null && Directory.Exists(definition.BaseRoot))
            SetCurrentFolder(definition.BaseRoot, definition, recordHistory: true);
        else
        {
            _folderListLoadCts?.Cancel();
            _currentFolderPath = null;
            _currentDefinition = null;
            SetSearchScopeContext(null, group);
        }
        _scopeSearch.SelectedIndex = scope;
        if (scope == ScopeSelection) _pendingSelectionScope = _lastSelectionScope; // the same selection, not whatever is selected in the folder now
        await SearchAsync();
    }

    private const int ScopeAll = 0, ScopeGroup = 1, ScopeBase = 2, ScopeFolder = 3, ScopeSelection = 4; // the order of the list next to the search

    /// <summary>
    /// The selected files and folders as a search filter: relative paths with "/" inside one base (the open one when the first item lies in it, or else
    /// the most specific base that holds it). Items outside that base, or the base itself, are left out. Null with the reason when nothing is left.
    /// </summary>
    private static SelectionScope? ResolveSelectionScope(IReadOnlyList<string> chosen, IReadOnlyList<IndexDefinition> definitions,
        IndexDefinition? currentDefinition, out string problem)
    {
        problem = "";
        if (chosen.Count == 0) { problem = "Selecciona primero los ficheros o carpetas en los que buscar."; return null; }
        var definition = currentDefinition is not null && IsWithinRoot(chosen[0], currentDefinition.BaseRoot)
            ? currentDefinition
            : definitions.Where(candidate => IsWithinRoot(chosen[0], candidate.BaseRoot)).OrderByDescending(candidate => candidate.BaseRoot.Length).FirstOrDefault();
        if (definition is null) { problem = "Lo seleccionado no está en ninguna base ni en el Inbox."; return null; }
        var files = new List<string>();
        var folders = new List<string>();
        foreach (var path in chosen)
        {
            if (!IsWithinRoot(path, definition.BaseRoot) || PathsEqual(path, definition.BaseRoot)) continue;
            var key = Path.GetRelativePath(definition.BaseRoot, path).Replace('\\', '/');
            if (Directory.Exists(path)) folders.Add(key); else files.Add(key);
        }
        if (files.Count + folders.Count == 0) { problem = "Lo seleccionado no está dentro de la base: elige ficheros o carpetas de una misma base."; return null; }
        return new SelectionScope(definition, files, folders);
    }

    private static (IndexDefinition? Definition, string FolderPrefix) ResolveSearchScope(int scope, IndexDefinition? currentDefinition, string? currentFolder)
    {
        if (scope == ScopeBase && currentDefinition is not null) return (currentDefinition, "");
        if (scope == ScopeFolder && currentDefinition is not null)
        {
            if (string.IsNullOrWhiteSpace(currentFolder) || !IsWithinRoot(currentFolder, currentDefinition.BaseRoot))
                return (currentDefinition, "");
            var prefix = Path.GetRelativePath(currentDefinition.BaseRoot, currentFolder).Replace('\\', '/');
            return (currentDefinition, prefix == "." ? "" : prefix);
        }
        return (null, "");
    }

    private void SetSearchScopeContext(IndexDefinition? definition, string? group = null)
    {
        _openGroup = definition is null ? group : null;
        _scopeSearch.IsEnabled = definition is not null || _openGroup is not null;
        if (!_scopeSearch.IsEnabled) _scopeSearch.SelectedIndex = 0;
    }
}
