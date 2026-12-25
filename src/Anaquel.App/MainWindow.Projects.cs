using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using Scrinium.Core.Projects;
using Scrinium.Search.Indexing;

namespace Anaquel
{
    /// <summary>Projects: folders of the Inbox where something is written, with the «Documentalista» that finds what the bases have about it.</summary>
    public partial class MainWindow
    {
        ProjectWindow _projectWindow;

        /// <summary>What a folder's menu offers about projects, in the tree and in the list; null outside the Inbox and inside a project.</summary>
        (string Header, PackIconKind Icon, Action Run)? ProjectActionFor(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (!FileOps.IsSameOrInside(path, Config.InboxPath)) return ProjectFolder.IsProject(path) ? ("Reabrir proyecto", PackIconKind.NotebookEditOutline, () => ReopenProject(path)) : null;
            if (FileOps.SamePath(path, Config.InboxPath) || FileOps.SamePath(path, Project.HomeIn(Config.InboxPath))) return ("Nuevo proyecto…", PackIconKind.NotebookPlusOutline, NewProject);
            if (ProjectFolder.IsProject(path)) return ("Documentalista…", PackIconKind.NotebookEditOutline, () => OpenProject(path));
            if (!InsideProject(path)) return ("Convertir en proyecto", PackIconKind.NotebookPlusOutline, () => MakeProject(path));
            return null;
        }

        void AddProjectEntries(string path, Func<string, PackIconKind, Action, bool, MenuItem> add, ContextMenu menu)
        {
            if (!(ProjectActionFor(path) is { } action)) return;
            menu.Items.Add(new Separator());
            add(action.Header, action.Icon, action.Run, true);
        }

        /// <summary>The list's menus are built once: this puts the entry in one, hidden, and returns what sets it for the folder the menu opens on (null = none).</summary>
        Action<string> ProjectEntryIn(ContextMenu menu)
        {
            Action run = null;
            var separator = new Separator();
            var item = new MenuItem();
            item.Click += (_, __) => run?.Invoke();
            menu.Items.Add(separator);
            menu.Items.Add(item);
            return path =>
            {
                var action = ProjectActionFor(path);
                separator.Visibility = item.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
                run = action?.Run;
                if (action == null) return;
                item.Header = action.Value.Header;
                item.Icon = new PackIcon { Kind = action.Value.Icon, Width = 16, Height = 16 };
            };
        }

        static bool InsideProject(string path)
        {
            for (var folder = Path.GetDirectoryName(path.TrimEnd('\\', '/')); folder != null && FileOps.IsSameOrInside(folder, Config.InboxPath); folder = Path.GetDirectoryName(folder))
                if (ProjectFolder.IsProject(folder)) return true;
            return false;
        }

        /// <summary>A folder with the project's file and an empty note to start writing.</summary>
        void NewProject()
        {
            var name = PromptWindow.Ask(this, "Nuevo proyecto", "Nombre del proyecto:", "");
            if (name == null) return;
            name = name.Trim().TrimEnd('.', ' ');
            if (name.Length == 0) return;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Status.Text = "El nombre tiene caracteres no permitidos."; return; }
            var folder = Path.Combine(Project.HomeIn(Config.InboxPath), name);
            if (Directory.Exists(folder) || File.Exists(folder)) { Status.Text = "Ya existe «" + name + "» en Proyectos."; return; }
            try
            {
                Project.Create(folder);
                var note = Path.Combine(folder, name + ".md");
                File.WriteAllText(note, "# " + name + "\r\n\r\n", new UTF8Encoding(false));
                AppLog.Info("Proyecto nuevo: " + folder);
                _ = IndexAfterTransferAsync(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(note, note) }, false);
                RefreshTreeFolders(Config.InboxPath);
                _ = RevealFileAsync(note);
                Status.Text = "Proyecto «" + name + "» creado. Escribe en su nota y, cuando quieras documentación, botón derecho en la carpeta › Documentalista…";
            }
            catch (Exception ex) { App.Log("Proyecto.Nuevo", ex); Status.Text = "No se pudo crear el proyecto: " + ex.Message; }
        }

        void MakeProject(string folder)
        {
            try
            {
                Project.Create(folder);
                AppLog.Info("Carpeta convertida en proyecto: " + folder);
                RefreshTreeFolders(Path.GetDirectoryName(folder.TrimEnd('\\', '/')));
                if (FileOps.SamePath(folder, _current)) _ = _list.RefreshAsync();
                SelectInTree(folder);
                OpenProject(folder);
            }
            catch (Exception ex) { App.Log("Proyecto.Convertir", ex); Status.Text = "No se pudo convertir en proyecto: " + ex.Message; }
        }

        void OpenProject(string folder)
        {
            if (_projectWindow != null)
            {
                if (FileOps.SamePath(_projectWindow.Folder, folder))
                {
                    if (_projectWindow.WindowState == WindowState.Minimized) _projectWindow.WindowState = WindowState.Normal;
                    _projectWindow.Activate();
                    return;
                }
                _projectWindow.Close();
            }
            try
            {
                // No owner: an owned window stays in front, and it would cover the document asked for
                var window = _projectWindow = new ProjectWindow(_config, _secrets, _index, Project.Load(folder), SettleEditsIn, path => { ShowFromTray(); var task = RevealFileAsync(path); },
                    files => { ShowFromTray(); AskFiles(files); }, CloseProject);
                window.Closed += (_, __) => { if (ReferenceEquals(_projectWindow, window)) _projectWindow = null; };
                window.Show();
            }
            catch (Exception ex) { App.Log("Proyecto.Abrir", ex); Status.Text = "No se pudo abrir el proyecto: " + ex.Message; }
        }

        /// <summary>Finished with it: its folder goes, whole, to the base the user chooses. It is still a project, so it can be brought back.</summary>
        async Task CloseProject(string folder)
        {
            if (_pickerOpen) return;
            if (_catalog.Entries.Count == 0 || DateTime.UtcNow - _catalog.LastScanUtc > TimeSpan.FromSeconds(60)) _catalog.Refresh(Roots());
            var name = Path.GetFileName(folder.TrimEnd('\\', '/'));
            _pickerOpen = true;
            string destination;
            try
            {
                var dialog = new FolderPickerWindow(_catalog, _config, SaveConfigQuietly, "Cerrar proyecto — elegir carpeta", "Archivar «" + name + "» en…", "Archivar") { Owner = (Window)_projectWindow ?? this };
                destination = dialog.ShowDialog() == true ? dialog.SelectedPath : null;
            }
            finally { _pickerOpen = false; }
            if (destination == null) return;
            if (FileOps.IsSameOrInside(destination, Config.InboxPath))
            {
                MessageBox.Show((Window)_projectWindow ?? this, "Esa carpeta está en el Inbox. Para cerrar el proyecto, elige una carpeta de una base.", "Cerrar proyecto", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            RememberDestination(destination);
            _projectWindow?.Close();
            ShowFromTray();
            if (await Transfer(new List<string> { folder }, destination, false) == 0) return; // Transfer has said why
            AppLog.Info("Proyecto cerrado: " + folder + " → " + destination);
            Status.Text = "Proyecto «" + name + "» cerrado y archivado en «" + destination + "». Para volver a él: botón derecho en su carpeta › Reabrir proyecto.";
        }

        /// <summary>Back to the Inbox, where it can be worked on, and open.</summary>
        async void ReopenProject(string folder)
        {
            try
            {
                var home = Project.HomeIn(Config.InboxPath);
                var name = Path.GetFileName(folder.TrimEnd('\\', '/'));
                if (Directory.Exists(Path.Combine(home, name))) { Status.Text = "Ya hay un proyecto «" + name + "» en el Inbox: cámbiale el nombre a uno de los dos."; return; }
                Directory.CreateDirectory(home);
                if (await Transfer(new List<string> { folder }, home, false) == 0) return;
                RefreshTreeFolders(Config.InboxPath);
                OpenProject(Path.Combine(home, name));
            }
            catch (Exception ex) { App.Log("Proyecto.Reabrir", ex); Status.Text = "No se pudo reabrir el proyecto: " + ex.Message; }
        }

        /// <summary>Offers to save what is being written in a project before it is read; without it, what is read is what was saved. False = stop.</summary>
        bool SettleEditsIn(string folder)
        {
            if (!IsEditing || !_dirty || !FileOps.IsSameOrInside(_editPath, folder)) return true;
            var answer = MessageBox.Show(_projectWindow ?? (Window)this, "«" + Path.GetFileName(_editPath) + "» tiene cambios sin guardar.\n\nSí: guardarlos y seguir\nNo: seguir con lo último guardado\nCancelar: no hacer nada",
                "Documentalista", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveEditor();
        }
    }
}
