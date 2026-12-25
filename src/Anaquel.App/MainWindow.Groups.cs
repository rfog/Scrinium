using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>Groups of bases: headings of the tree that keep the list short. Only names (<see cref="BaseGrouping"/>): no folder and no index changes with them.</summary>
    public partial class MainWindow
    {
        /// <summary>The groups first, then the bases in none.</summary>
        IEnumerable<FolderNode> CreateBaseNodes()
        {
            FolderNode Node(string root) => new FolderNode(root, _config.BaseName(root)) { IsLocalBase = _config.IsLocalBase(root) };
            foreach (var group in _config.BaseGroups)
            {
                var name = group.Name;
                yield return FolderNode.CreateGroup(name, BaseGrouping.Members(group, _config.Bases).Where(Directory.Exists).Select(Node),
                    _config.ExpandedGroups.Any(g => BaseGrouping.SameName(g, name)), expanded => RememberExpanded(name, expanded));
            }
            foreach (var root in _config.Bases.Where(b => BaseGrouping.Of(_config.BaseGroups, b) == null && Directory.Exists(b))) yield return Node(root);
        }

        /// <summary>Kept in memory and written with the next change of the settings, or when the window closes: opening a group is not worth a file.</summary>
        void RememberExpanded(string group, bool expanded)
        {
            _config.ExpandedGroups.RemoveAll(g => BaseGrouping.SameName(g, group));
            if (expanded) _config.ExpandedGroups.Add(group);
        }

        /// <summary>The branches of the tree, with the bases inside the groups as if they hung from the root (and the groups themselves).</summary>
        IEnumerable<FolderNode> TopNodes()
        {
            foreach (var node in Tree.ItemsSource as IEnumerable<FolderNode> ?? Enumerable.Empty<FolderNode>())
            {
                yield return node;
                if (node.IsGroup) foreach (var root in node.Children) yield return root;
            }
        }

        FolderNode GroupNodeOf(FolderNode root) => TopNodes().FirstOrDefault(n => n.IsGroup && n.Children.Contains(root));

        BaseGroup SelectedGroup => Tree.SelectedItem is FolderNode { IsGroup: true } node ? BaseGrouping.Named(_config.BaseGroups, node.Name) : null;

        /// <summary>The group selected in the tree, or the one of the base being browsed; null = none.</summary>
        BaseGroup CurrentGroup => SelectedGroup ?? (string.IsNullOrEmpty(_root) ? null : BaseGrouping.Of(_config.BaseGroups, _root));

        void OnGroupSelected(FolderNode node)
        {
            var count = node.Children.Count;
            Status.Text = "Grupo «" + node.Name + "»: " + (count == 0 ? "todavía sin bases. Botón derecho en una base › Grupo, para meterla." : count == 1 ? "1 base." : count + " bases.")
                + (count > 0 ? " Para buscar solo en él, elige «Solo este grupo» junto a la lupa." : "");
        }

        void AddGroupEntries(FolderNode node, Func<string, PackIconKind, Action, bool, MenuItem> add, ContextMenu menu)
        {
            var group = BaseGrouping.Named(_config.BaseGroups, node.Name);
            if (group == null) return;
            var at = _config.BaseGroups.IndexOf(group);
            add("Buscar en este grupo", PackIconKind.Magnify, () => SearchInGroup(node), node.Children.Count > 0);
            add("Añadir una base al grupo…", PackIconKind.FolderPlusOutline, () => AddBaseFolder(group.Name), true);
            menu.Items.Add(new Separator());
            add("Cambiar nombre…", PackIconKind.Pencil, () => RenameGroup(group), true);
            add("Subir", PackIconKind.ArrowUp, () => MoveGroup(group, -1), at > 0);
            add("Bajar", PackIconKind.ArrowDown, () => MoveGroup(group, 1), at < _config.BaseGroups.Count - 1);
            menu.Items.Add(new Separator());
            add("Quitar el grupo (sus bases se quedan)", PackIconKind.FolderRemoveOutline, () => RemoveGroup(group), true);
        }

        /// <summary>«Grupo ▸»: where a base is, and where it can go.</summary>
        MenuItem GroupMenu(string root)
        {
            var now = BaseGrouping.Of(_config.BaseGroups, root);
            var menu = new MenuItem { Header = "Grupo", Icon = new PackIcon { Kind = PackIconKind.FolderMultipleOutline } };
            void Add(string header, bool isChecked, Action action)
            {
                var item = new MenuItem { Header = header, IsChecked = isChecked };
                item.Click += (_, __) => action();
                menu.Items.Add(item);
            }
            foreach (var group in _config.BaseGroups) Add(group.Name.Replace("_", "__"), group == now, () => PutInGroup(root, group.Name));
            Add("Ninguno", now == null, () => PutInGroup(root, null));
            menu.Items.Add(new Separator());
            Add("Grupo nuevo…", false, () =>
            {
                var name = PromptWindow.Ask(this, "Grupo nuevo", "Nombre del grupo", "");
                if (!string.IsNullOrWhiteSpace(name)) PutInGroup(root, name.Trim());
            });
            return menu;
        }

        void PutInGroup(string root, string group)
        {
            var before = BaseGrouping.Of(_config.BaseGroups, root);
            if (group == null ? before == null : before != null && BaseGrouping.SameName(before.Name, group)) return;
            BaseGrouping.Put(_config.BaseGroups, root, group);
            AppLog.Info("Base " + root + (group == null ? " fuera del grupo «" + before.Name + "»" : " en el grupo «" + group + "»"));
            GroupsChanged();
            SelectInTree(root);
            Say("«" + _config.BaseName(root) + "» " + (group == null ? "ya no está en ningún grupo." : "está ahora en el grupo «" + group + "».") + " Su carpeta y su índice no cambian.");
        }

        void RenameGroup(BaseGroup group)
        {
            var before = group.Name;
            var name = PromptWindow.Ask(this, "Cambiar el nombre del grupo", "Nombre", before);
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == before) return;
            if (!BaseGrouping.Rename(_config.BaseGroups, group, name)) { Status.Text = "Ya hay un grupo que se llama «" + name.Trim() + "»."; return; }
            foreach (var saved in _config.SavedSearches.Where(s => s.Group != null && BaseGrouping.SameName(s.Group, before))) saved.Group = group.Name;
            var expanded = _config.ExpandedGroups.Any(g => BaseGrouping.SameName(g, before));
            RememberExpanded(before, false);
            RememberExpanded(group.Name, expanded);
            AppLog.Info("Grupo renombrado: «" + before + "» → «" + group.Name + "»");
            GroupsChanged(group.Name);
        }

        void MoveGroup(BaseGroup group, int delta)
        {
            var at = _config.BaseGroups.IndexOf(group);
            var to = at + delta;
            if (at < 0 || to < 0 || to >= _config.BaseGroups.Count) return;
            _config.BaseGroups.RemoveAt(at);
            _config.BaseGroups.Insert(to, group);
            GroupsChanged(group.Name);
        }

        /// <summary>For the toolbar button, which also removes bases: a group is often called like the base it came from, and one was taken for the other.</summary>
        bool ConfirmRemoveGroup(BaseGroup group) =>
            MessageBox.Show(this, "Lo seleccionado es el grupo «" + group.Name + "», no una base.\n\n¿Quitar el grupo? "
                + (group.Bases.Count == 0 ? "Está vacío." : "Sus bases (" + group.Bases.Count + ") no se quitan: pasan a la raíz del árbol.")
                + "\n\nSi lo que quieres es quitar una base, pulsa No y selecciónala en el árbol.",
                "Quitar el grupo", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

        void RemoveGroup(BaseGroup group)
        {
            _config.BaseGroups.Remove(group);
            RememberExpanded(group.Name, false);
            AppLog.Info("Grupo quitado: «" + group.Name + "» (" + group.Bases.Count + " bases)");
            GroupsChanged();
            Status.Text = "Grupo «" + group.Name + "» quitado." + (group.Bases.Count > 0 ? " Sus bases están ahora en la raíz, con sus índices." : "");
        }

        void SearchInGroup(FolderNode node)
        {
            node.IsSelected = true;
            SearchScopeBox.SelectedIndex = ScopeGroup;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        /// <summary>Saves and draws the tree again, on the group given or else on the folder being shown.</summary>
        void GroupsChanged(string select = null)
        {
            SaveConfigQuietly();
            RefreshRoots();
            UpdateUnreadSuffixes();
            if (select != null && TopNodes().FirstOrDefault(n => n.IsGroup && BaseGrouping.SameName(n.Name, select)) is { } node) node.IsSelected = true;
            else SyncTreeToCurrent();
        }

        /// <summary>After the tree is drawn again: its selection arrives later and would write over the message.</summary>
        void Say(string text) => Dispatcher.BeginInvoke(new Action(() => Status.Text = text), System.Windows.Threading.DispatcherPriority.Background);

        void CreateBasesFromSubfolders(string folder)
        {
            (List<BaseGrouping.Candidate> Folders, int LooseFiles) found;
            try { found = BaseGrouping.Subfolders(folder, _config.Bases); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Status.Text = "No se ha podido leer la carpeta: " + ex.Message; return; }
            if (found.Folders.Count == 0) { Status.Text = "Esa carpeta no tiene subcarpetas."; return; }

            var parent = _config.Bases.FirstOrDefault(b => FileOps.SamePath(b, folder));
            var suggested = parent != null ? _config.BaseName(parent) : BaseNaming.FolderName(folder);
            var answer = SubfolderBasesWindow.Ask(this, folder, suggested, found.Folders, found.LooseFiles, parent != null, _config.BaseGroups.Select(g => g.Name));
            if (answer == null) return;

            // The bases made from a base of this computer are of this computer too: its folders must not turn up on the others
            var local = parent != null && _config.IsLocalBase(parent);
            var made = 0;
            foreach (var candidate in answer.Value.Chosen)
            {
                if (!candidate.IsBase)
                {
                    var name = BaseGrouping.FreeName(candidate.Name, answer.Value.Group ?? suggested, _config.Bases.Select(_config.BaseName));
                    _config.Bases.Add(candidate.Path);
                    if (local) _config.LocalBases.Add(new LocalBase { Path = candidate.Path });
                    _config.RenameBase(candidate.Path, name);
                    made++;
                }
                if (answer.Value.Group != null) BaseGrouping.Put(_config.BaseGroups, candidate.Path, answer.Value.Group);
            }
            AppLog.Info("Bases por subcarpeta de " + folder + ": " + made + " nuevas" + (answer.Value.Group != null ? ", en el grupo «" + answer.Value.Group + "»" : ""));
            if (answer.Value.Group != null) RememberExpanded(answer.Value.Group, true);
            var removed = answer.Value.RemoveParent && parent != null;
            if (removed) TakeOutBase(parent);
            GroupsChanged(answer.Value.Group);
            var dropped = removed ? " " + DropIndexOf(parent) : "";
            Say(made == 0 ? "Listo." + dropped : (made == 1 ? "1 base nueva. Falta crear su índice" : made + " bases nuevas. Falta crear sus índices") + ", en «Índices…»."
                + (removed ? dropped : parent != null ? " Cuando estén, puedes quitar la base grande." : ""));
        }
    }
}
