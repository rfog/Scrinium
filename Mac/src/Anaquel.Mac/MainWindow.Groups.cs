using Avalonia.Controls;
using Scrinium.Core;
using Scrinium.Search;

namespace Anaquel.Mac;

/// <summary>Groups of bases: headings of the tree that keep the list short. Only names (<see cref="BaseGrouping"/>): no folder and no index changes with them.</summary>
internal sealed partial class MainWindow
{
    private sealed record GroupTag(string Name);

    /// <summary>The group the tree or a saved search points at while no base is open; the one of the open base is worked out from the base.</summary>
    private string? _openGroup;

    private BaseGroup? CurrentGroup => _openGroup is not null
        ? BaseGrouping.Named(_config.BaseGroups, _openGroup)
        : _currentDefinition is { } definition ? BaseGrouping.Of(_config.BaseGroups, definition.BaseRoot) : null;

    private List<IndexDefinition> BasesOf(BaseGroup group) => _config.Bases.Where(definition => group.Bases.Any(root => PathsEqual(root, definition.BaseRoot))).ToList();

    /// <summary>The groups first, then the bases in none, as in Scrinium for Windows.</summary>
    private List<TreeViewItem> CreateBaseNodes()
    {
        TreeViewItem Node(IndexDefinition definition)
        {
            var node = CreateTreeItem(definition.BaseRoot, definition.Name, definition);
            node.ContextMenu = CreateBaseContextMenu(definition);
            ToolTip.SetTip(node, BaseTreeTip(definition));
            AttachTreeContextMenuHandler(node);
            return node;
        }
        var nodes = new List<TreeViewItem>();
        foreach (var group in _config.BaseGroups)
        {
            var name = group.Name;
            var node = new TreeViewItem { Header = name, Tag = new GroupTag(name), ContextMenu = CreateGroupContextMenu(group),
                IsExpanded = _config.ExpandedGroups.Any(expanded => BaseGrouping.SameName(expanded, name)) };
            ToolTip.SetTip(node, "Grupo de bases");
            node.FontWeight = Avalonia.Media.FontWeight.SemiBold; // this tree has no icons, and a group can be called like a base
            // Both events come up from the folders inside too
            node.Expanded += (_, e) => { if (ReferenceEquals(e.Source, node)) RememberExpanded(name, true); };
            node.Collapsed += (_, e) => { if (ReferenceEquals(e.Source, node)) RememberExpanded(name, false); };
            AttachTreeContextMenuHandler(node);
            foreach (var definition in BasesOf(group).Where(definition => Directory.Exists(definition.BaseRoot)))
            {
                var child = Node(definition);
                child.FontWeight = Avalonia.Media.FontWeight.Normal;
                node.Items.Add(child);
            }
            nodes.Add(node);
        }
        nodes.AddRange(_config.Bases.Where(definition => BaseGrouping.Of(_config.BaseGroups, definition.BaseRoot) is null && Directory.Exists(definition.BaseRoot)).Select(Node));
        return nodes;
    }

    /// <summary>Kept in memory and written with the next change of the settings, or when the window closes: opening a group is not worth a file.</summary>
    private void RememberExpanded(string group, bool expanded)
    {
        _config.ExpandedGroups.RemoveAll(name => BaseGrouping.SameName(name, group));
        if (expanded) _config.ExpandedGroups.Add(group);
    }

    /// <summary>The branches of the tree, with the bases inside the groups as if they hung from the root.</summary>
    private IEnumerable<TreeViewItem> TopTreeNodes() => _tree.Items.OfType<TreeViewItem>()
        .SelectMany(node => node.Tag is GroupTag ? node.Items.OfType<TreeViewItem>().Prepend(node) : new[] { node });

    private void ShowGroup(GroupTag tag)
    {
        if (BaseGrouping.Named(_config.BaseGroups, tag.Name) is not { } group) return;
        _showingFavoritesRoot = false;
        _folderListLoadCts?.Cancel();
        _currentFolderPath = null;
        _currentDefinition = null;
        SetSearchScopeContext(null, group.Name);
        var bases = BasesOf(group).Where(definition => Directory.Exists(definition.BaseRoot)).ToList();
        _items.ItemsSource = bases.Select(definition => FileEntry.Directory(definition.BaseRoot)).ToArray();
        _location.Text = "Grupo «" + group.Name + "»";
        _preview.Text = "Elige una base del grupo para abrirla.";
        _status.Text = "Grupo «" + group.Name + "»: " + (bases.Count == 0 ? "todavía sin bases. Botón derecho en una base ▸ Grupo, para meterla."
            : (bases.Count == 1 ? "1 base." : bases.Count + " bases.") + " Para buscar solo en él, elige «Solo este grupo» junto a la búsqueda.");
        foreach (var button in new[] { _favoriteButton, _removeSavedSearchButton, _renameSavedSearchButton, _removeBaseButton, _updateIndexButton, _rebuildIndexButton, _indexSettingsButton })
            button.IsEnabled = false;
        UpdateNavigationButtons();
    }

    private ContextMenu CreateGroupContextMenu(BaseGroup group)
    {
        var menu = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var at = _config.BaseGroups.IndexOf(group);
        Add("Buscar en este grupo", () => SearchInGroup(group), group.Bases.Count > 0);
        Add("Añadir una base al grupo…", () => _ = AddBaseAsync(group.Name));
        menu.Items.Add(new Separator());
        Add("Cambiar nombre…", () => _ = RenameGroupAsync(group));
        Add("Subir", () => MoveGroup(group, -1), at > 0);
        Add("Bajar", () => MoveGroup(group, 1), at < _config.BaseGroups.Count - 1);
        menu.Items.Add(new Separator());
        Add("Quitar el grupo (sus bases se quedan)", () => RemoveGroup(group));
        return menu;
    }

    /// <summary>«Grupo ▸»: where a base is, and where it can go.</summary>
    private MenuItem CreateGroupMenu(IndexDefinition definition)
    {
        var now = BaseGrouping.Of(_config.BaseGroups, definition.BaseRoot);
        var menu = new MenuItem { Header = "Grupo" };
        void Add(string header, bool chosen, Action action)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = chosen };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        foreach (var group in _config.BaseGroups) Add(group.Name.Replace("_", "__"), group == now, () => PutInGroup(definition, group.Name));
        Add("Ninguno", now is null, () => PutInGroup(definition, null));
        menu.Items.Add(new Separator());
        var add = new MenuItem { Header = "Grupo nuevo…" };
        add.Click += async (_, _) =>
        {
            var name = await new TextPromptDialog("Grupo nuevo", "Nombre del grupo", "").ShowDialog<string?>(this);
            if (!string.IsNullOrWhiteSpace(name)) PutInGroup(definition, name.Trim());
        };
        menu.Items.Add(add);
        return menu;
    }

    private void PutInGroup(IndexDefinition definition, string? group)
    {
        var before = BaseGrouping.Of(_config.BaseGroups, definition.BaseRoot);
        if (group is null ? before is null : before is not null && BaseGrouping.SameName(before.Name, group)) return;
        BaseGrouping.Put(_config.BaseGroups, definition.BaseRoot, group!); // null: back to the root
        MacAppLog.Info("Base " + definition.BaseRoot + (group is null ? $" fuera del grupo «{before!.Name}»" : $" en el grupo «{group}»"));
        if (!GroupsChanged()) return;
        SelectTreeFolder(definition.BaseRoot, definition);
        SayAfterTree($"«{definition.Name}» " + (group is null ? "ya no está en ningún grupo." : $"está ahora en el grupo «{group}».") + " Su carpeta y su índice no cambian.");
    }

    private async Task RenameGroupAsync(BaseGroup group)
    {
        var before = group.Name;
        var name = await new TextPromptDialog("Cambiar el nombre del grupo", "Nombre", before).ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == before) return;
        if (!BaseGrouping.Rename(_config.BaseGroups, group, name)) { _status.Text = $"Ya hay un grupo que se llama «{name.Trim()}»."; return; }
        foreach (var saved in _config.SavedSearches.Where(saved => saved.Group is not null && BaseGrouping.SameName(saved.Group, before))) saved.Group = group.Name;
        var expanded = _config.ExpandedGroups.Any(item => BaseGrouping.SameName(item, before));
        RememberExpanded(before, false);
        RememberExpanded(group.Name, expanded);
        MacAppLog.Info($"Grupo renombrado: «{before}» → «{group.Name}»");
        GroupsChanged(group.Name);
    }

    private void MoveGroup(BaseGroup group, int delta)
    {
        var at = _config.BaseGroups.IndexOf(group);
        var to = at + delta;
        if (at < 0 || to < 0 || to >= _config.BaseGroups.Count) return;
        _config.BaseGroups.RemoveAt(at);
        _config.BaseGroups.Insert(to, group);
        GroupsChanged(group.Name);
    }

    private void RemoveGroup(BaseGroup group)
    {
        _config.BaseGroups.Remove(group);
        RememberExpanded(group.Name, false);
        MacAppLog.Info($"Grupo quitado: «{group.Name}» ({group.Bases.Count} bases)");
        if (GroupsChanged()) SayAfterTree($"Grupo «{group.Name}» quitado." + (group.Bases.Count > 0 ? " Sus bases están ahora en la raíz, con sus índices." : ""));
    }

    private void SearchInGroup(BaseGroup group)
    {
        SelectGroup(group.Name);
        SetSearchScopeContext(null, group.Name);
        _scopeSearch.SelectedIndex = ScopeGroup;
        _query.Focus();
        _query.SelectAll();
    }

    private void SelectGroup(string name)
    {
        if (_tree.Items.OfType<TreeViewItem>().FirstOrDefault(node => node.Tag is GroupTag tag && BaseGrouping.SameName(tag.Name, name)) is { } node) SelectAndRevealTreeItem(node);
    }

    /// <summary>Saves and draws the tree again, on the group given or else on the folder being shown. False when it could not be saved.</summary>
    private bool GroupsChanged(string? select = null)
    {
        var saved = true;
        try { SaveConfig(); }
        catch (Exception ex)
        {
            saved = false;
            MacAppLog.Warn("No se pudieron guardar los grupos de bases: " + ex.Message);
            SayAfterTree("No se pudieron guardar los grupos: " + ex.Message);
        }
        RefreshTree();
        if (select is not null) SelectGroup(select);
        return saved;
    }

    /// <summary>After the tree is drawn again: what its selection says arrives later and would write over the message.</summary>
    private void SayAfterTree(string text) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _status.Text = text, Avalonia.Threading.DispatcherPriority.Background);

    private async Task CreateBasesFromSubfoldersAsync(string folder)
    {
        List<BaseGrouping.Candidate> folders;
        int loose;
        try
        {
            (folders, loose) = BaseGrouping.Subfolders(folder, _config.Bases.Select(definition => definition.BaseRoot));
            folders.RemoveAll(candidate => ContainsDirectorySymlink(candidate.Path, Path.GetPathRoot(Path.GetFullPath(candidate.Path))!)); // as «Añadir base»
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "No se ha podido leer la carpeta: " + ex.Message; return; }
        if (folders.Count == 0) { _status.Text = "Esa carpeta no tiene subcarpetas."; return; }

        var parent = _config.Bases.FirstOrDefault(definition => PathsEqual(definition.BaseRoot, folder));
        var suggested = parent?.Name ?? BaseNaming.FolderName(folder);
        var answer = await new SubfolderBasesDialog(folder, suggested, folders, loose, parent is not null, _config.BaseGroups.Select(group => group.Name)).ShowDialog<SubfolderBasesChoice?>(this);
        if (answer is null) return;

        // The bases made from a base of this Mac are of this Mac too: its folders must not turn up on the other computers
        var local = parent is not null && IsLocalBase(parent.BaseRoot);
        var made = 0;
        foreach (var candidate in answer.Chosen)
        {
            if (!candidate.IsBase)
            {
                var definition = new IndexDefinition { Name = BaseGrouping.FreeName(candidate.Name, answer.Group ?? suggested, _config.Bases.Select(item => item.Name)), BaseRoot = candidate.Path, PortableId = candidate.Path };
                _config.Bases.Add(definition);
                if (local) SetBaseLocal(definition, true);
                made++;
            }
            if (answer.Group is not null) BaseGrouping.Put(_config.BaseGroups, candidate.Path, answer.Group);
        }
        MacAppLog.Info($"Bases por subcarpeta de {folder}: {made} nuevas" + (answer.Group is not null ? $", en el grupo «{answer.Group}»" : ""));
        if (answer.Group is not null) RememberExpanded(answer.Group, true);
        var removed = answer.RemoveParent && parent is not null;
        if (removed) TakeOutBase(parent!);
        if (!GroupsChanged(answer.Group)) return;
        var gone = removed ? $" La base «{parent!.Name}» ya no está en la lista." : "";
        SayAfterTree(made == 0 ? "Listo." + gone : (made == 1 ? "1 base nueva. Falta crear su índice" : made + " bases nuevas. Falta crear sus índices") + ", en «Administrar índices…»."
            + (removed ? gone : parent is not null ? " Cuando estén, puedes quitar la base grande." : ""));
    }
}
