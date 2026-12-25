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
    private async Task SaveCurrentSearchAsync()
    {
        var query = _query.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            _status.Text = "Escribe primero la búsqueda que quieres guardar.";
            return;
        }
        var name = await new TextPromptDialog("Guardar búsqueda", "Nombre de la búsqueda", query).ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(name)) return;
        var group = _scopeSearch.SelectedIndex > ScopeAll && (_scopeSearch.SelectedIndex == ScopeGroup || _openGroup is not null) ? CurrentGroup?.Name : null;
        var definition = _scopeSearch.SelectedIndex > ScopeGroup ? SearchDefinitionForCurrentFolder() : null;
        var folderPath = _scopeSearch.SelectedIndex == ScopeFolder && definition is not null && !string.IsNullOrWhiteSpace(_currentFolderPath) &&
                         IsWithinRoot(_currentFolderPath, definition.BaseRoot) &&
                         !PathsEqual(_currentFolderPath, definition.BaseRoot)
            ? _currentFolderPath
            : null;
        var existing = _config.SavedSearches.FirstOrDefault(saved => string.Equals(saved.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (existing is null)
        {
            _config.SavedSearches.Add(new SavedSearch { Name = name, Query = query,
                BaseRoot = definition is null ? null : IsWithinRoot(definition.BaseRoot, _inboxDirectory) ? "{Inbox}" : definition.BaseRoot,
                FolderPath = folderPath, Group = group });
        }
        else
        {
            existing.Query = query;
            existing.BaseRoot = definition is null ? null : IsWithinRoot(definition.BaseRoot, _inboxDirectory) ? "{Inbox}" : definition.BaseRoot;
            existing.FolderPath = folderPath;
            existing.Group = group;
        }
        SaveConfig();
        RebuildSavedSearchTree();
        _status.Text = $"Búsqueda guardada como «{name}».";
    }

    private void RebuildSavedSearchTree()
    {
        if (_savedSearchesNode is null) return;
        _savedSearchesNode.Items.Clear();
        foreach (var saved in _config.SavedSearches.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var node = new TreeViewItem { Header = saved.Name, Tag = new SavedSearchTag(saved) };
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "Renombrar…" };
            rename.Click += async (_, _) => await RenameSavedSearchAsync(saved);
            var remove = new MenuItem { Header = "Quitar esta búsqueda" };
            remove.Click += (_, _) => RemoveSavedSearch(saved);
            menu.Items.Add(rename);
            menu.Items.Add(remove);
            node.ContextMenu = menu;
            AttachTreeContextMenuHandler(node);
            _savedSearchesNode.Items.Add(node);
        }
    }

    private void RemoveSelectedSavedSearch()
    {
        if (_tree.SelectedItem is not TreeViewItem { Tag: SavedSearchTag tag }) return;
        RemoveSavedSearch(tag.Search);
    }

    private void RemoveSavedSearch(SavedSearch search)
    {
        if (!_config.SavedSearches.Remove(search)) return;
        SaveConfig();
        RebuildSavedSearchTree();
        _removeSavedSearchButton.IsEnabled = false;
        _renameSavedSearchButton.IsEnabled = false;
        _status.Text = $"Búsqueda «{search.Name}» quitada.";
    }

    private async Task RenameSelectedSavedSearchAsync()
    {
        if (_tree.SelectedItem is not TreeViewItem { Tag: SavedSearchTag tag }) return;
        await RenameSavedSearchAsync(tag.Search);
    }

    private async Task RenameSavedSearchAsync(SavedSearch search)
    {
        var name = await new TextPromptDialog("Renombrar búsqueda", "Nuevo nombre", search.Name).ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(name) || string.Equals(name, search.Name, StringComparison.Ordinal)) return;
        if (_config.SavedSearches.Any(saved => !ReferenceEquals(saved, search) &&
            string.Equals(saved.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            _status.Text = "Ya existe una búsqueda guardada con ese nombre.";
            return;
        }
        search.Name = name;
        SaveConfig();
        RebuildSavedSearchTree();
        _status.Text = $"Búsqueda renombrada a «{name}».";
    }

    private async Task RunSavedSearchAsync(SavedSearch saved)
    {
        if (!string.IsNullOrWhiteSpace(saved.Group))
        {
            if (BaseGrouping.Named(_config.BaseGroups, saved.Group) is not { } group)
            {
                _status.Text = $"El grupo «{saved.Group}», donde buscaba, ya no existe. Guarda la búsqueda otra vez con el mismo nombre.";
                return;
            }
            _currentDefinition = null;
            _currentFolderPath = null;
            SetSearchScopeContext(null, group.Name);
            _scopeSearch.SelectedIndex = ScopeGroup;
            _query.Text = saved.Query;
            await SearchAsync();
            return;
        }
        var isInboxSearch = string.Equals(saved.BaseRoot, "{Inbox}", StringComparison.Ordinal) ||
            (!string.IsNullOrWhiteSpace(saved.BaseRoot) && PathsEqual(saved.BaseRoot, _inboxDirectory));
        var definition = isInboxSearch ? CreateInboxIndexDefinition() : string.IsNullOrWhiteSpace(saved.BaseRoot)
            ? null
            : _config.Bases.FirstOrDefault(baseDefinition => PathsEqual(baseDefinition.BaseRoot, saved.BaseRoot));
        if (!string.IsNullOrWhiteSpace(saved.BaseRoot) && !isInboxSearch && definition is null)
        {
            _status.Text = "La base de esta búsqueda ya no está configurada.";
            return;
        }
        var folder = definition?.BaseRoot;
        var scope = definition is null ? ScopeAll : ScopeBase;
        if (definition is not null && !string.IsNullOrWhiteSpace(saved.FolderPath) && Directory.Exists(saved.FolderPath) &&
            IsWithinRoot(saved.FolderPath, definition.BaseRoot))
        {
            folder = saved.FolderPath;
            scope = ScopeFolder;
        }
        _currentDefinition = definition;
        _currentFolderPath = folder;
        SetSearchScopeContext(definition);
        _scopeSearch.SelectedIndex = scope;
        _query.Text = saved.Query;
        await SearchAsync();
    }
}
