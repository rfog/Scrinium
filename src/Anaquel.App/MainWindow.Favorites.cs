using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;

namespace Anaquel
{
    /// <summary>The "Favoritos" branch under the Inbox: pin the folder being shown, unpin from the button or the tree's context menu.</summary>
    public partial class MainWindow
    {
        FolderNode _favoritesNode;

        bool IsFavorite(string path) => !string.IsNullOrEmpty(path) && _config.FavoriteFolders.Any(p => FileOps.SamePath(p, path));

        void ToggleFavorite(string path)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.Directory.Exists(path))
            {
                Status.Text = "Abre primero una carpeta para anclarla a favoritos.";
                return;
            }

            var name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
            if (IsFavorite(path))
            {
                _config.FavoriteFolders.RemoveAll(p => FileOps.SamePath(p, path));
                Status.Text = "«" + (name.Length > 0 ? name : path) + "» ya no está en favoritos.";
            }
            else
            {
                _config.FavoriteFolders.Add(path);
                Status.Text = "«" + (name.Length > 0 ? name : path) + "» añadida a favoritos.";
                // Favourites are shared, the base is not: the other computers will list a folder they do not have (and hide it)
                if (_config.LocalBases.Any(b => FileOps.IsSameOrInside(path, b.Path)) && !string.IsNullOrWhiteSpace(MachineSettings.Current.SharedFolder))
                    Status.Text += " Está en una base solo de este equipo: los demás equipos no la verán.";
            }
            AppLog.Info((IsFavorite(path) ? "Favorito añadido: " : "Favorito quitado: ") + path);
            SaveConfigQuietly();
            RebuildFavorites();
            UpdateFavoriteButton();
        }

        /// <summary>Re-reads the favorites branch in place, so the tree keeps its selection and expansion.</summary>
        void RebuildFavorites()
        {
            if (_favoritesNode == null) return;
            _favoritesNode.Children.Clear();
            foreach (var path in _config.FavoriteFolders.Where(System.IO.Directory.Exists))
                _favoritesNode.Children.Add(FolderNode.CreateFavoriteEntry(path));
        }

        /// <summary>Moving inside the centre view (double-click a folder, Back, Up) keeps the tree on the same folder.</summary>
        void SyncTreeToCurrent()
        {
            if (string.IsNullOrEmpty(_current) || FeedPanel.Visibility == Visibility.Visible || InDevonthink) return;
            if (Tree.SelectedItem is FolderNode selected && FileOps.SamePath(selected.FullPath, _current)) return;
            SelectInTree(_current); // _navTarget is already this folder, so the selection does not navigate again
        }

        /// <summary>The star shows whether the folder in view is already a favorite.</summary>
        void UpdateFavoriteButton()
        {
            var favorite = IsFavorite(_current);
            if (FavoriteButton.Content is PackIcon icon) icon.Kind = favorite ? PackIconKind.Star : PackIconKind.StarOutline;
            FavoriteButton.ToolTip = favorite ? "Quitar esta carpeta de favoritos" : "Añadir esta carpeta a favoritos";
        }

        static TreeViewItem ItemUnder(DependencyObject source)
        {
            while (source != null && !(source is TreeViewItem))
                source = source is System.Windows.Media.Visual || source is System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            return source as TreeViewItem;
        }

        void OnTreeContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            // The event bubbles through every ancestor item: only the item that was actually clicked builds the menu
            if (!ReferenceEquals(sender, ItemUnder(e.OriginalSource as DependencyObject))) return;

            var node = (sender as FrameworkElement)?.DataContext as FolderNode;
            if (node == null || node.IsFavoritesRoot || node.IsSavedRoot) { e.Handled = true; return; }

            var menu = new ContextMenu { PlacementTarget = (FrameworkElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            MenuItem Add(string header, PackIconKind icon, Action action, bool enabled = true)
            {
                var item = new MenuItem { Header = header, Icon = new PackIcon { Kind = icon }, IsEnabled = enabled };
                item.Click += (_, __) => action();
                menu.Items.Add(item);
                return item;
            }

            if (node.IsDevonthinkNode)
            {
                Add("Volver a leer de DEVONthink", PackIconKind.Refresh, () => ReloadDevonthinkNode(node));
                if (node.Devonthink != null)
                {
                    var url = "x-devonthink-item://" + node.Devonthink.GroupUuid;
                    Add("Copiar enlace de DEVONthink", PackIconKind.LinkVariant, () =>
                    {
                        try { Clipboard.SetText(url); Status.Text = "Enlace copiado: " + url; }
                        catch (Exception ex) { Status.Text = "No se pudo copiar: " + ex.Message; }
                    });
                }
                Add("Configurar DEVONthink…", PackIconKind.CogOutline, () => OpenSettings("devonthink"));
            }
            else if (node.IsGroup) AddGroupEntries(node, Add, menu);
            else if (node.Saved != null)
            {
                var saved = node.Saved;
                Add("Renombrar…", PackIconKind.Pencil, () => RenameSavedSearch(saved));
                Add("Quitar esta búsqueda", PackIconKind.DeleteOutline, () => RemoveSavedSearch(saved));
            }
            else if (node.Feed != null)
            {
                var source = node.Feed;
                Add("Añadir feed…", PackIconKind.RssBox, AddFeedFromTree);
                Add("Marcar todos como leídos", PackIconKind.CheckAll, () => { var ignored = MarkFeedsReadAsync(new[] { source }); });
            }
            else if (node.IsFeedRoot)
            {
                Add("Añadir feed…", PackIconKind.RssBox, AddFeedFromTree);
                Add("Marcar todos los feeds como leídos", PackIconKind.CheckAll, () => { var ignored = MarkFeedsReadAsync(_config.FeedSources.ToList()); });
            }
            else
            {
                var path = node.FullPath;
                var favorite = IsFavorite(path);
                Add(favorite ? "Quitar de favoritos" : "Añadir a favoritos", favorite ? PackIconKind.StarOff : PackIconKind.StarOutline, () => ToggleFavorite(path));

                if (CanDeleteTreeNode(node))
                    Add("Eliminar (a la Papelera)", PackIconKind.DeleteOutline, () => DeleteTreeNode(node));

                AddProjectEntries(path, Add, menu);
                if (node.Children.Count > 0 && !IsInside(path, Config.InboxPath))
                    Add("Crear una base por cada subcarpeta…", PackIconKind.FolderMultiplePlusOutline, () => CreateBasesFromSubfolders(path));

                // Bases (not the Inbox, not folders inside them) can be reordered
                var index = _config.Bases.FindIndex(b => FileOps.SamePath(b, path));
                if (index >= 0 && IsRootNode(node))
                {
                    menu.Items.Add(new Separator());
                    Add("Cambiar nombre…", PackIconKind.Pencil, () => RenameBase(path));
                    if (_config.IsLocalBase(path)) Add("Compartir con los demás equipos", PackIconKind.FolderNetworkOutline, () => ToggleBaseLocal(path));
                    else Add("Solo en este equipo", PackIconKind.FolderHome, () => ToggleBaseLocal(path));
                    menu.Items.Add(GroupMenu(path));
                    menu.Items.Add(new Separator());
                    var group = BaseGrouping.Of(_config.BaseGroups, path);
                    var siblings = _config.Bases.Where(b => BaseGrouping.Of(_config.BaseGroups, b) == group).ToList();
                    Add("Subir", PackIconKind.ArrowUp, () => MoveBase(path, -1), !FileOps.SamePath(siblings[0], path));
                    Add("Bajar", PackIconKind.ArrowDown, () => MoveBase(path, 1), !FileOps.SamePath(siblings[siblings.Count - 1], path));
                }
            }

            ((FrameworkElement)sender).ContextMenu = menu;
            // Opened by hand: assigning ContextMenu from inside ContextMenuOpening is not reliably picked up for a templated item
            menu.IsOpen = true;
            e.Handled = true;
        }

        /// <summary>Moves a base up or down in the tree; the order is the one in the configuration.</summary>
        void MoveBase(string path, int delta)
        {
            if (!BaseGrouping.Move(_config.Bases, _config.BaseGroups, path, delta)) return;
            AppLog.Info("Base reordenada (" + (delta < 0 ? "subir" : "bajar") + "): " + path);
            SaveConfigQuietly();
            RefreshRoots();
            UpdateUnreadSuffixes();
            SelectInTree(path);
        }

        /// <summary>Marks every entry of the given feeds as read (downloading the feed first if it has not been loaded yet).</summary>
        async System.Threading.Tasks.Task MarkFeedsReadAsync(System.Collections.Generic.IReadOnlyList<Scrinium.Feeds.FeedSource> sources)
        {
            var marked = 0;
            Status.Text = "Marcando como leídas…";
            try
            {
                foreach (var source in sources)
                {
                    var entries = await _feeds.FetchAsync(source, false);
                    foreach (var entry in entries)
                    {
                        if (_feeds.ReadState.IsRead(entry.Id)) continue;
                        _feeds.ReadState.MarkRead(entry.Id);
                        marked++;
                    }
                }
                AppLog.Info("Feeds marcados como leídos: " + marked + " entrada(s) de " + string.Join(", ", sources.Select(s => "«" + s.Name + "»")));
                _feeds.SaveReadState();
                foreach (var item in _feedLoaded) item.IsRead = _feeds.ReadState.IsRead(item.Entry.Id); // the open list follows
                UpdateUnreadSuffixes();
                if (FeedPanel.Visibility == Visibility.Visible) { ApplyFeedFilter(); UpdateFeedButtons(); }
                Status.Text = marked + " entrada(s) marcadas como leídas.";
            }
            catch (Exception ex)
            {
                App.Log("MarkFeedsRead", ex);
                Status.Text = "No se pudieron marcar como leídas: " + ex.Message;
            }
        }
    }
}
