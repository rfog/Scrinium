using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Collections;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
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
    private static TreeViewItem? FindTreeItemAtSource(object? source)
    {
        return (source as Avalonia.Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
    }

    private bool QueueTreeContextMenu(TreeViewItem? item, DispatcherPriority? priority = null)
    {
        if (item?.ContextMenu is not { } menu) return false;
        _tree.SelectedItem = item;
        if (_treeContextMenuPending) return true;

        _treeContextMenuPending = true;
        // Open after the native secondary-click sequence so Avalonia/macOS does not dismiss the menu immediately.
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                menu.PlacementTarget = item;
                // Open() uses the control to which Avalonia actually attached this
                // ContextMenu, while PlacementTarget still positions it on the selected
                // row. A recycled/detached TreeViewItem can differ from that owner; passing
                // it to Open(Control) throws and leaves the tree actions unavailable.
                (menu.Tag as Action)?.Invoke();
                menu.Open();
            }
            finally { _treeContextMenuPending = false; }
        }, priority ?? DispatcherPriority.Input);
        return true;
    }

    /// <summary>
    /// What a menu shows is decided before it opens: an entry that appears in Opened finds the menu already sized without it. Opening is only raised when
    /// Avalonia opens the menu; the ones opened here by hand run the action kept in Tag.
    /// </summary>
    private static void PrepareOnOpening(ContextMenu menu, Action prepare)
    {
        menu.Tag = prepare;
        menu.Opening += (_, _) => prepare();
    }

    private void AttachTreeContextMenuHandler(TreeViewItem item)
    {
        item.ContextRequested += (_, e) => e.Handled = QueueTreeContextMenu(item);
        if (item.ContextMenu is { } menu)
            menu.Opened += (_, _) => MacAppLog.Info($"Menú del árbol abierto: {item.Header}");
    }

    private async Task AddBaseAsync(string? group = null)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Elige una carpeta de solo lectura para Scrinium",
            AllowMultiple = false,
        });
        var path = MacStorageItemPaths.GetLocalPathsAndDispose(folders).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        if (_config.Bases.Any(b => PathsEqual(b.BaseRoot, path))) return;
        if (MacWritableFolderPolicy.Overlaps(path, _dataDirectory))
        {
            _status.Text = "La carpeta elegida se solapa con los datos internos de Scrinium y no se puede indexar.";
            return;
        }
        if (MacWritableFolderPolicy.Overlaps(path, _inboxDirectory))
        {
            _status.Text = "La carpeta elegida se solapa con el Inbox, que no se puede indexar.";
            return;
        }
        if (!string.IsNullOrWhiteSpace(_config.WatchFolder) && MacWritableFolderPolicy.Overlaps(_config.WatchFolder, path))
        {
            _status.Text = "La carpeta elegida se solapa con la carpeta vigilada del Inbox y no se puede indexar.";
            return;
        }
        // The outputs (cache, PDF and summaries of feeds, processed audio) may be inside a base, as in Anaquel for Windows; the tools and the
        // app's own data may not
        var writablePaths = new[]
        {
            _config.Audio.ToolsFolder,
            Path.Combine(_dataDirectory, "AudioCache"),
        };
        if (writablePaths.Any(candidate => !string.IsNullOrWhiteSpace(candidate) && MacWritableFolderPolicy.IsWithin(candidate, path)))
        {
            _status.Text = "La carpeta elegida contiene la carpeta de herramientas de audio o datos internos de Scrinium y no se puede indexar.";
            return;
        }
        if (ContainsDirectorySymlink(path, Path.GetPathRoot(Path.GetFullPath(path))!))
        {
            _status.Text = "La carpeta base no puede atravesar enlaces simbólicos.";
            return;
        }

        // Name (the folder's by default) and whether it stays on this Mac, as Scrinium for Windows asks when a base is added
        var folderName = BaseNaming.FolderName(path);
        var choice = await new BaseNameDialog(path, folderName, localOnly: false, adding: true,
            sharing: !string.IsNullOrWhiteSpace(_machineSettings.SharedFolder)).ShowDialog<BaseNameChoice?>(this);
        if (choice is null) return;
        var definition = new IndexDefinition { Name = string.IsNullOrWhiteSpace(choice.Name) ? path : choice.Name, BaseRoot = path, PortableId = path };
        _config.Bases.Add(definition);
        if (choice.LocalOnly) SetBaseLocal(definition, true);
        if (group is not null)
        {
            BaseGrouping.Put(_config.BaseGroups, path, group);
            RememberExpanded(group, true);
        }
        SaveConfig();
        RefreshTree();
        MacAppLog.Info("Base añadida" + (choice.LocalOnly ? " (solo en este Mac)" : "") + ": " + path + " como «" + definition.Name + "»");
        _status.Text = $"Base «{definition.Name}» añadida en modo de solo lectura" + (choice.LocalOnly ? ", solo en este Mac" : "") +
                       $". Los índices se guardan en «{_indexDirectory}»; los archivos de la base no se modifican.";
    }

    private void RemoveSelectedBase()
    {
        if (_currentDefinition is not { } definition) return;
        TakeOutBase(definition);
        SaveConfig();
        RefreshTree();
        _items.ItemsSource = Array.Empty<FileEntry>();
        _preview.Text = "Selecciona una carpeta para explorar.";
        _status.Text = $"Base «{definition.Name}» quitada de la configuración. Su carpeta y su índice local se conservaron.";
    }

    /// <summary>Takes a base out of the list; the caller saves and draws the tree again.</summary>
    private void TakeOutBase(IndexDefinition definition)
    {
        _config.Bases.Remove(definition);
        BaseGrouping.Put(_config.BaseGroups, definition.BaseRoot, null);
        if (IsLocalBase(definition.BaseRoot)) SetBaseLocal(definition, false);
        _config.FavoriteFolders.RemoveAll(path => IsWithinRoot(path, definition.BaseRoot) && !_config.Bases.Any(other => IsWithinRoot(path, other.BaseRoot))); // one in another base stays
        // What «Verificar cambios» and «Texto de los PDF» remembered of it, as on Windows
        try { new IntegrityService(_dataDirectory).DeleteState(definition.BaseRoot); Scrinium.Core.IntegrityStore.Delete(definition.BaseRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MacAppLog.Warn($"No se pudo borrar el estado de verificación de {definition.BaseRoot}: {ex.Message}"); }
    }

    private void RefreshTree()
    {
        FeedTreeStatusService.RetainConfiguredSources(_feedEntryCache, _config.Feeds);
        var previousPath = _currentFolderPath;
        var previousDefinition = _currentDefinition;
        _showingFavoritesRoot = false;
        _backHistory.Clear();
        _forwardHistory.Clear();
        var inboxNode = CreateTreeItem(_inboxDirectory, "Inbox local", null);
        _favoritesNode = new TreeViewItem { Header = "Favoritos", Tag = new FavoriteRootTag() };
        RebuildFavoritesTree();
        _savedSearchesNode = new TreeViewItem { Header = "Búsquedas", Tag = new SavedSearchRootTag() };
        RebuildSavedSearchTree();
        var baseNodes = CreateBaseNodes();
        var allFeedsTag = new FeedTag(null, IsAll: true);
        var feedsNode = new TreeViewItem { Header = "Feeds", Tag = allFeedsTag, ContextMenu = CreateFeedContextMenu(allFeedsTag) };
        AttachTreeContextMenuHandler(feedsNode);
        foreach (var source in _config.Feeds.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var feedTag = new FeedTag(source, IsAll: false);
            var sourceNode = new TreeViewItem { Header = source.Name, Tag = feedTag, ContextMenu = CreateFeedContextMenu(feedTag) };
            AttachTreeContextMenuHandler(sourceNode);
            feedsNode.Items.Add(sourceNode);
        }
        var roots = MacTreeRootOrder.Arrange(inboxNode, _favoritesNode, _savedSearchesNode, baseNodes, feedsNode, CreateDevonthinkTreeNode());
        _tree.Items.Clear();
        foreach (var root in roots) _tree.Items.Add(root);
        UpdateFeedTreeUnreadSuffixes();
        if (!string.IsNullOrWhiteSpace(previousPath) && Directory.Exists(previousPath) &&
            (previousDefinition is null
                ? IsWithinRoot(previousPath, _inboxDirectory)
                : _config.Bases.Contains(previousDefinition) && IsWithinRoot(previousPath, previousDefinition.BaseRoot)))
        {
            _currentFolderPath = previousPath;
            _currentDefinition = previousDefinition;
            SetSearchScopeContext(previousDefinition ?? (IsWithinRoot(previousPath, _inboxDirectory) ? CreateInboxIndexDefinition() : null));
            ShowCurrentFolder();
            SelectTreeFolder(previousPath, previousDefinition);
        }
        else if (roots.Count > 0)
        {
            if (ChooseInitialFolder(_inboxDirectory, _config.Bases.Select(baseDefinition => baseDefinition.BaseRoot)) is { } initialPath &&
                TopTreeNodes().Select(root => root.Tag).OfType<FolderTag>().FirstOrDefault(tag => PathsEqual(tag.Path, initialPath)) is { } initialFolder)
                SetCurrentFolder(initialFolder.Path, initialFolder.Definition, recordHistory: false);
            else
                roots[0].IsSelected = true;
        }
        else
        {
            _folderListLoadCts?.Cancel();
            _currentFolderPath = null;
            _currentDefinition = null;
            SetSearchScopeContext(null);
        }
        UpdateNavigationButtons();
    }

    internal static string? ChooseInitialFolder(string inboxPath, IEnumerable<string> baseRoots)
    {
        if (Directory.Exists(inboxPath)) return Path.GetFullPath(inboxPath);
        return baseRoots.FirstOrDefault(Directory.Exists) is { } baseRoot ? Path.GetFullPath(baseRoot) : null;
    }

    private TreeViewItem CreateTreeItem(string path, string title, IndexDefinition? definition)
    {
        var node = new TreeViewItem { Header = title, Tag = new FolderTag(path, definition, Subdirectories: null, HasSubdirectories: false) };
        CompleteTreeItem(node, path, definition);
        return node;
    }

    /// <summary>From here on, a level of the tree draws only the rows in view: with tens of thousands of folders the window hung for minutes.</summary>
    private const int LargeTreeLevel = 200;

    /// <summary>The nodes of large levels that have only their name: the menu, and the look at whether there are folders inside, wait until they are needed.</summary>
    private readonly ConditionalWeakTable<TreeViewItem, FolderTag> _bareTreeItems = new();

    private TreeViewItem CreateBareTreeItem(string path, string title, IndexDefinition? definition)
    {
        var tag = new FolderTag(path, definition, Subdirectories: null, HasSubdirectories: false);
        var node = new TreeViewItem { Header = title, Tag = tag };
        _bareTreeItems.Add(node, tag);
        node.AttachedToVisualTree += (_, _) => EnsureTreeItem(node);
        return node;
    }

    private void EnsureTreeItem(TreeViewItem node)
    {
        if (!_bareTreeItems.TryGetValue(node, out var tag)) return;
        _bareTreeItems.Remove(node);
        CompleteTreeItem(node, tag.Path, tag.Definition);
    }

    private void CompleteTreeItem(TreeViewItem node, string path, IndexDefinition? definition)
    {
        var hasSubdirectories = HasVisibleSubdirectories(path);
        node.Tag = new FolderTag(path, definition, Subdirectories: null, HasSubdirectories: hasSubdirectories);
        var isBaseChild = definition is not null && IsWithinRoot(path, definition.BaseRoot);
        var isInboxChild = IsWithinRoot(path, _inboxDirectory);
        if (isBaseChild || isInboxChild) node.ContextMenu = CreateFolderContextMenu(path, definition);
        if (node.ContextMenu is not null)
        {
            // Handle the request on the item itself as well as on the TreeView. On macOS
            // Avalonia may raise ContextRequested from the realized TreeViewItem without
            // preserving that item as the source seen by the parent control.
            AttachTreeContextMenuHandler(node);
        }
        DragDrop.SetAllowDrop(node, true);
        DragDrop.AddDragOverHandler(node, (_, e) =>
        {
            e.Handled = true;
            var internalPaths = e.DataTransfer.TryGetValue(InternalPathFormat);
            if (internalPaths is { Count: > 0 })
            {
                var valid = CanDropInternalPaths(internalPaths, path);
                TrackTreeDragHover(node, valid);
                e.DragEffects = valid
                    ? e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? DragDropEffects.Copy : DragDropEffects.Move
                    : DragDropEffects.None;
            }
            else
            {
                var valid = e.DataTransfer.Contains(DataFormat.File) && CanAcceptExternalDrop(path);
                TrackTreeDragHover(node, valid);
                e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            }
        });
        DragDrop.AddDropHandler(node, async (_, e) => await HandleTreeDropAsync(path, e));
        if (hasSubdirectories)
        {
            node.Items.Add(new TreeViewItem { Header = "…" });
            node.Expanded += (_, _) => PopulateChildren(node);
        }
    }

    private ContextMenu CreateBaseContextMenu(IndexDefinition definition)
    {
        var menu = new ContextMenu();
        var siblings = _config.Bases.Where(other => BaseGrouping.Of(_config.BaseGroups, other.BaseRoot) == BaseGrouping.Of(_config.BaseGroups, definition.BaseRoot)).ToList();
        var currentIndex = siblings.IndexOf(definition);
        var up = new MenuItem { Header = "Subir", IsEnabled = currentIndex > 0 };
        var down = new MenuItem { Header = "Bajar", IsEnabled = currentIndex >= 0 && currentIndex < siblings.Count - 1 };
        up.Click += (_, _) => MoveConfiguredBase(definition, -1);
        down.Click += (_, _) => MoveConfiguredBase(definition, 1);
        var favorite = new MenuItem();
        void UpdateFavoriteHeader() => favorite.Header = _config.FavoriteFolders.Any(path => PathsEqual(path, definition.BaseRoot))
            ? "Quitar de favoritos"
            : "Añadir a favoritos";
        UpdateFavoriteHeader();
        favorite.Click += (_, _) => ToggleFavoritePath(definition.BaseRoot);
        menu.Opened += (_, _) => UpdateFavoriteHeader();
        menu.Items.Add(favorite);
        menu.Items.Add(up);
        menu.Items.Add(down);
        menu.Items.Add(new Separator());
        var rename = new MenuItem { Header = "Cambiar nombre…" };
        rename.Click += async (_, _) => await RenameBaseAsync(definition);
        menu.Items.Add(rename);
        var local = new MenuItem();
        void UpdateLocalHeader() => local.Header = IsLocalBase(definition.BaseRoot) ? "Compartir con los demás equipos" : "Solo en este Mac";
        UpdateLocalHeader();
        local.Click += (_, _) => ToggleBaseLocal(definition);
        menu.Opened += (_, _) => UpdateLocalHeader();
        menu.Items.Add(local);
        menu.Items.Add(CreateGroupMenu(definition));
        menu.Items.Add(SubfolderBasesEntry(definition.BaseRoot));
        var options = new MenuItem { Header = "Opciones del índice…" };
        options.Click += async (_, _) =>
        {
            if (FindBaseTreeNode(definition) is { } node) node.IsSelected = true;
            await ConfigureSelectedIndexAsync();
        };
        menu.Items.Add(options);
        return menu;
    }

    /// <summary>Gives a base a name of its own (empty = its folder's). Only how it is shown changes: the folder and its index stay as they are.</summary>
    private async Task RenameBaseAsync(IndexDefinition definition)
    {
        var choice = await new BaseNameDialog(definition.BaseRoot, definition.Name, IsLocalBase(definition.BaseRoot), adding: false,
            sharing: !string.IsNullOrWhiteSpace(_machineSettings.SharedFolder)).ShowDialog<BaseNameChoice?>(this);
        if (choice is null) return;
        var before = definition.Name;
        definition.Name = choice.Name;
        if (choice.LocalOnly != IsLocalBase(definition.BaseRoot)) SetBaseLocal(definition, choice.LocalOnly);
        SaveConfig();
        if (FindBaseTreeNode(definition) is { } node)
        {
            node.Header = definition.Name;
            ToolTip.SetTip(node, BaseTreeTip(definition));
        }
        if (before != definition.Name) MacAppLog.Info($"Base renombrada: «{before}» → «{definition.Name}» ({definition.BaseRoot})");
        _status.Text = $"La base se llama ahora «{definition.Name}»" + (IsLocalBase(definition.BaseRoot) ? " y es solo de este Mac." : ".");
    }

    /// <summary>A base of this Mac only, or shared with the other computers again (only the list of bases changes: the folder and its index stay).</summary>
    private void ToggleBaseLocal(IndexDefinition definition)
    {
        var local = !IsLocalBase(definition.BaseRoot);
        SetBaseLocal(definition, local);
        SaveConfig();
        if (FindBaseTreeNode(definition) is { } node) ToolTip.SetTip(node, BaseTreeTip(definition));
        MacAppLog.Info((local ? "Base solo en este Mac: " : "Base compartida otra vez: ") + definition.BaseRoot);
        var sharing = !string.IsNullOrWhiteSpace(_machineSettings.SharedFolder);
        _status.Text = local
            ? $"«{definition.Name}» es ahora solo de este Mac" + (sharing ? ": los demás equipos dejarán de verla." : ".")
            : $"«{definition.Name}» se comparte otra vez" + (sharing ? " con los demás equipos." : " (cuando se comparta la configuración).");
    }

    /// <summary>What the tree tells about a base: its folder, when the name differs, and whether it is of this Mac only.</summary>
    private string BaseTreeTip(IndexDefinition definition) =>
        definition.BaseRoot + (IsLocalBase(definition.BaseRoot) ? "\nSolo en este Mac" : "");

    private MenuItem SubfolderBasesEntry(string folder)
    {
        var item = new MenuItem { Header = "Crear una base por cada subcarpeta…" };
        item.Click += async (_, _) => await CreateBasesFromSubfoldersAsync(folder);
        return item;
    }

    private ContextMenu CreateFolderContextMenu(string path, IndexDefinition? definition)
    {
        var menu = new ContextMenu();
        var favorite = new MenuItem();
        void UpdateFavoriteHeader() => favorite.Header = _config.FavoriteFolders.Any(candidate => PathsEqual(candidate, path))
            ? "Quitar de favoritos"
            : "Añadir a favoritos";
        UpdateFavoriteHeader();
        favorite.Click += (_, _) => ToggleFavoritePath(path);
        menu.Items.Add(favorite);

        var isBaseRoot = definition is not null && PathsEqual(path, definition.BaseRoot);
        var isInboxRoot = PathsEqual(path, _inboxDirectory);
        if (!isBaseRoot && !isInboxRoot)
        {
            if (definition is not null) menu.Items.Add(SubfolderBasesEntry(path));
            var trash = new MenuItem { Header = "Mover carpeta a la Papelera…" };
            trash.Click += async (_, _) => await TrashManagedPathsAsync(new[] { path });
            menu.Items.Add(trash);
        }
        if (isInboxRoot && OffersInboxIndexOptions())
        {
            var options = new MenuItem { Header = "Opciones del índice…" };
            options.Click += async (_, _) => await ConfigureInboxIndexAsync();
            menu.Items.Add(options);
        }
        var setProject = ProjectEntryIn(menu);
        PrepareOnOpening(menu, () => { UpdateFavoriteHeader(); setProject(path); });
        return menu;
    }

    private ContextMenu CreateFeedContextMenu(FeedTag tag)
    {
        var menu = new ContextMenu();
        var add = new MenuItem { Header = "Añadir feed…" };
        add.Click += async (_, _) => await AddFeedAsync();
        var markRead = new MenuItem { Header = tag.Source is null ? "Marcar todos los feeds como leídos" : "Marcar todos como leídos" };
        markRead.Click += async (_, _) => await MarkTreeFeedsReadAsync(tag.Source is null ? _config.Feeds.ToArray() : new[] { tag.Source });
        menu.Items.Add(add);
        menu.Items.Add(markRead);
        return menu;
    }

    private async Task MarkTreeFeedsReadAsync(IReadOnlyList<FeedSource> sources)
    {
        if (sources.Count == 0) return;
        await LoadFeedsAsync(sources.Count == 1 ? sources[0] : null);
        if (_loadedFeedEntries.Count == 0) return;
        foreach (var entry in _loadedFeedEntries) _readState.MarkRead(entry);
        try
        {
            _readState.Save();
            UpdateFeedTreeUnreadSuffixes();
            RefreshFeedItems();
            _status.Text = $"{_loadedFeedEntries.Count} entradas marcadas como leídas.";
        }
        catch (Exception ex) { _status.Text = "No se pudieron marcar como leídas: " + ex.Message; }
    }

    private void MoveConfiguredBase(IndexDefinition definition, int delta)
    {
        if (!TryMoveBase(_config.Bases, _config.BaseGroups, definition, delta)) return;
        try
        {
            SaveConfig();
            RefreshTree();
            SelectTreeFolder(definition.BaseRoot, definition);
            _status.Text = $"Base «{definition.Name}» reordenada.";
        }
        catch (Exception ex)
        {
            TryMoveBase(_config.Bases, _config.BaseGroups, definition, -delta);
            _status.Text = "No se pudo guardar el orden de las bases: " + ex.Message;
            RefreshTree();
        }
    }

    /// <summary>Swaps a base with its neighbour in the same group (or among the ones of the root). False at either end.</summary>
    internal static bool TryMoveBase(List<IndexDefinition> bases, List<BaseGroup> groups, IndexDefinition definition, int delta)
    {
        var order = bases.Select(item => item.BaseRoot).ToList();
        if (!BaseGrouping.Move(order, groups, definition.BaseRoot, delta)) return false;
        var target = order.FindIndex(root => PathsEqual(root, definition.BaseRoot));
        var index = bases.IndexOf(definition);
        (bases[index], bases[target]) = (bases[target], bases[index]);
        return true;
    }

    private void PopulateChildren(TreeViewItem parent)
    {
        EnsureTreeItem(parent);
        if (parent.Tag is not FolderTag tag || parent.Items.Count != 1 || parent.Items[0] is not TreeViewItem placeholder || !Equals(placeholder.Header, "…")) return;
        var subdirectories = GetSubdirectories(tag.Path);
        parent.Tag = tag with { Subdirectories = subdirectories, HasSubdirectories = subdirectories.Count > 0 };
        parent.Items.Clear();
        static string NameOf(string directory) => Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        if (subdirectories.Count > LargeTreeLevel)
        {
            parent.ItemsPanel = new FuncTemplate<Panel?>(() => new TreeLevelPanel());
            parent.ItemsSource = subdirectories.Select(directory => CreateBareTreeItem(directory, NameOf(directory), tag.Definition)).ToList();
            return;
        }
        parent.ClearValue(ItemsControl.ItemsPanelProperty);
        foreach (var directory in subdirectories) parent.Items.Add(CreateTreeItem(directory, NameOf(directory), tag.Definition));
    }

    private async Task OnTreeSelectionChangedAsync()
    {
        _treeActionsButton.IsEnabled = _tree.SelectedItem is TreeViewItem { ContextMenu: not null };
        if (_editInboxOfficeContextItem is not null) _editInboxOfficeContextItem.IsEnabled = false;
        if (_tree.SelectedItem is not TreeViewItem selected) return;
        if (selected.Tag is DevonthinkRootTag or DevonthinkGroupTag)
        {
            await ShowDevonthinkTreeNodeAsync(selected);
            return;
        }
        if (selected.Tag is FavoriteRootTag)
        {
            if (CaptureCurrentLocation() is { } previous && !previous.IsFavoritesRoot)
            {
                _backHistory.Push(previous);
                _forwardHistory.Clear();
            }
            _showingFavoritesRoot = true;
            _folderListLoadCts?.Cancel();
            _currentFolderPath = null;
            _currentDefinition = null;
            SetSearchScopeContext(null);
            _items.ItemsSource = _config.FavoriteFolders.Where(Directory.Exists).Distinct(PathComparer())
                .Select(FileEntry.Directory).ToArray();
            _location.Text = "Favoritos";
            _preview.Text = "Selecciona una carpeta favorita para abrirla.";
            _status.Text = $"Favoritos: {_config.FavoriteFolders.Count(Directory.Exists)} carpetas.";
            _favoriteButton.IsEnabled = false;
            _removeSavedSearchButton.IsEnabled = false;
            _renameSavedSearchButton.IsEnabled = false;
            _removeBaseButton.IsEnabled = false;
            UpdateNavigationButtons();
            return;
        }
        if (selected.Tag is GroupTag groupTag)
        {
            ShowGroup(groupTag);
            return;
        }
        if (selected.Tag is SavedSearchRootTag)
        {
            _showingFavoritesRoot = false;
            _folderListLoadCts?.Cancel();
            _currentFolderPath = null;
            _currentDefinition = null;
            SetSearchScopeContext(null);
            _items.ItemsSource = Array.Empty<object>();
            _location.Text = "Búsquedas guardadas";
            _preview.Text = "Selecciona una búsqueda del árbol para ejecutarla.";
            _status.Text = $"Búsquedas guardadas: {_config.SavedSearches.Count}.";
            _favoriteButton.IsEnabled = false;
            _removeSavedSearchButton.IsEnabled = false;
            _renameSavedSearchButton.IsEnabled = false;
            _removeBaseButton.IsEnabled = false;
            UpdateNavigationButtons();
            return;
        }
        if (selected.Tag is SavedSearchTag savedSearchTag)
        {
            _removeSavedSearchButton.IsEnabled = true;
            _renameSavedSearchButton.IsEnabled = true;
            _removeBaseButton.IsEnabled = false;
            _favoriteButton.IsEnabled = false;
            await RunSavedSearchAsync(savedSearchTag.Search);
            return;
        }
        if (selected.Tag is FolderTag tag)
        {
            _removeSavedSearchButton.IsEnabled = false;
            _renameSavedSearchButton.IsEnabled = false;
            SetCurrentFolder(tag.Path, tag.Definition, recordHistory: true);
            _openButton.IsEnabled = false;
            _organizePdfPagesButton.IsEnabled = false;
            _combinePdfButton.IsEnabled = false;
            _combinePdfButton.IsEnabled = false;
            _copyToInboxButton.IsEnabled = false;
            _moveToInboxButton.IsEnabled = false;
            _copyToFolderButton.IsEnabled = false;
            _moveToFolderButton.IsEnabled = false;
            _editInboxNoteButton.IsEnabled = false;
            _removeFeedButton.IsEnabled = false;
            _removeBaseButton.IsEnabled = tag.Definition is not null;
            _updateIndexButton.IsEnabled = tag.Definition is not null;
            _rebuildIndexButton.IsEnabled = tag.Definition is not null;
            _editFeedButton.IsEnabled = false;
            _indexSettingsButton.IsEnabled = tag.Definition is not null;
            _markReadButton.IsEnabled = false;
            _fullArticleButton.IsEnabled = false;
            _savePdfButton.IsEnabled = false;
            _summaryButton.IsEnabled = false;
            _translateButton.IsEnabled = false;
            return;
        }

        if (selected.Tag is FeedTag feedTag)
        {
            _showingFavoritesRoot = false;
            _removeSavedSearchButton.IsEnabled = false;
            _renameSavedSearchButton.IsEnabled = false;
            _openButton.IsEnabled = false;
            _organizePdfPagesButton.IsEnabled = false;
            _copyToInboxButton.IsEnabled = false;
            _moveToInboxButton.IsEnabled = false;
            _copyToFolderButton.IsEnabled = false;
            _moveToFolderButton.IsEnabled = false;
            _editInboxNoteButton.IsEnabled = false;
            _folderListLoadCts?.Cancel();
            _currentFolderPath = null;
            _currentDefinition = null;
            UpdateFavoriteButton();
            SetSearchScopeContext(null);
            _backHistory.Clear();
            _forwardHistory.Clear();
            UpdateNavigationButtons();
            _removeFeedButton.IsEnabled = feedTag.Source is not null;
            _removeBaseButton.IsEnabled = false;
            _editFeedButton.IsEnabled = feedTag.Source is not null;
            _indexSettingsButton.IsEnabled = false;
            _updateIndexButton.IsEnabled = false;
            _rebuildIndexButton.IsEnabled = false;
            await LoadFeedsAsync(feedTag.Source);
        }
    }

    private void SetCurrentFolder(string path, IndexDefinition? definition, bool recordHistory)
    {
        if (!CanNavigateToFolder(path, definition))
        {
            _status.Text = "La carpeta ya no existe, sale de su raíz o atraviesa un enlace simbólico.";
            return;
        }
        var currentLocation = CaptureCurrentLocation();
        var targetLocation = new FolderLocation(path, definition);
        if (recordHistory && currentLocation is not null && !SameLocation(currentLocation, targetLocation))
        {
            _backHistory.Push(currentLocation);
            _forwardHistory.Clear();
        }
        _currentFolderPath = path;
        _currentDefinition = definition;
        _showingFavoritesRoot = false;
        UpdateFavoriteButton();
        SetSearchScopeContext(definition);
        ShowCurrentFolder();
        UpdateNavigationButtons();
        SelectTreeFolder(path, definition);
    }

    private void SelectTreeFolder(string path, IndexDefinition? definition)
    {
        if (!Directory.Exists(path)) return;
        var root = TopTreeNodes()
            .Where(node => node.Tag is FolderTag tag &&
                           (definition is null ? tag.Definition is null : ReferenceEquals(tag.Definition, definition)) &&
                           IsWithinRoot(path, tag.Path))
            .OrderByDescending(node => ((FolderTag)node.Tag!).Path.Length)
            .FirstOrDefault();
        if (root is null || root.Tag is not FolderTag rootTag) return;
        if (root.Parent is TreeViewItem { Tag: GroupTag } heading) heading.IsExpanded = true;

        var relative = GetRelativePathWithinRoot(rootTag.Path, path);
        var current = root;
        if (relative != ".")
        {
            foreach (var segment in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                current.IsExpanded = true;
                PopulateChildren(current);
                var childNode = current.Items.OfType<TreeViewItem>()
                    .FirstOrDefault(child => child.Tag is FolderTag childTag &&
                        string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(childTag.Path)), segment,
                            PathSemantics.ComparisonForPath(childTag.Path)));
                if (childNode is null) return;
                RealizeTreeItem(current, childNode);
                current = childNode;
            }
        }

        SelectAndRevealTreeItem(current);
    }

    private void RefreshTreeFolderPath(string? path, IndexDefinition? definition)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var rootPath = definition?.BaseRoot ?? _inboxDirectory;
        var root = TopTreeNodes().FirstOrDefault(node =>
            node.Tag is FolderTag tag && tag.Definition == definition && PathsEqual(tag.Path, rootPath));
        if (root is null || !IsWithinRoot(path, rootPath)) return;

        var current = root;
        var relative = GetRelativePathWithinRoot(rootPath, path);
        if (relative != ".")
        {
            foreach (var segment in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                RefreshTreeNode(current, populateChildren: true);
                var child = current.Items.OfType<TreeViewItem>().FirstOrDefault(node =>
                    node.Tag is FolderTag childTag && string.Equals(
                        Path.GetFileName(Path.TrimEndingDirectorySeparator(childTag.Path)), segment,
                        PathSemantics.ComparisonForPath(childTag.Path)));
                if (child is null) return;
                RealizeTreeItem(current, child);
                current = child;
            }
        }

        RefreshTreeNode(current, populateChildren: current.IsExpanded);
        SelectAndRevealTreeItem(current);
    }

    private void SelectAndRevealTreeItem(TreeViewItem item)
    {
        if (!ReferenceEquals(_tree.SelectedItem, item)) _tree.SelectedItem = item;
        item.BringIntoView();
    }

    /// <summary>In a large level, a row that is not in view does not exist yet: without it there is nothing to select or to scroll to.</summary>
    private void RealizeTreeItem(TreeViewItem parent, TreeViewItem child)
    {
        EnsureTreeItem(child);
        if (parent.ItemsSource is null || child.GetVisualParent() is not null) return;
        parent.IsExpanded = true;
        _tree.UpdateLayout();
        parent.ScrollIntoView(child);
        _tree.UpdateLayout();
    }

    private void RefreshTreeNode(TreeViewItem node, bool populateChildren)
    {
        EnsureTreeItem(node);
        if (node.Tag is not FolderTag tag) return;
        var refreshed = tag with { Subdirectories = null, HasSubdirectories = HasVisibleSubdirectories(tag.Path) };
        node.Tag = refreshed;
        if (node.ItemsSource is not null) node.ItemsSource = null;
        node.Items.Clear();
        if (!refreshed.HasSubdirectories) return;
        node.Items.Add(new TreeViewItem { Header = "…" });
        if (populateChildren) PopulateChildren(node);
    }

    private void RefreshCurrentFolder()
    {
        RefreshTreeFolderPath(_currentFolderPath, _currentDefinition);
        ShowCurrentFolder();
    }
}
