using System.Text;
using Avalonia.Controls;
using Scrinium.Core;
using Scrinium.Core.Projects;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

/// <summary>Projects: folders of the Inbox where something is written, with the «Documentalista» that finds what the bases have about it.</summary>
internal sealed partial class MainWindow
{
    private ProjectWindow? _projectWindow;

    /// <summary>What a folder's menu offers about projects, in the tree and in the list; null outside the Inbox and inside a project.</summary>
    private (string Header, Action Run)? ProjectActionFor(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (!IsWithinRoot(path, _inboxDirectory)) return ProjectFolder.IsProject(path) ? ("Reabrir proyecto", () => _ = ReopenProjectAsync(path)) : null;
        if (PathsEqual(path, _inboxDirectory) || PathsEqual(path, Project.HomeIn(_inboxDirectory))) return ("Nuevo proyecto…", () => _ = NewProjectAsync());
        if (ProjectFolder.IsProject(path)) return ("Documentalista…", () => OpenProject(path));
        if (!InsideProject(path)) return ("Convertir en proyecto", () => MakeProject(path));
        return null;
    }

    /// <summary>Puts the entry in a menu, hidden, and returns what sets it for the folder the menu opens on (null = none).</summary>
    private Action<string?> ProjectEntryIn(ContextMenu menu)
    {
        Action? run = null;
        var separator = new Separator { IsVisible = false };
        var item = new MenuItem { IsVisible = false };
        item.Click += (_, _) => run?.Invoke();
        menu.Items.Add(separator);
        menu.Items.Add(item);
        return path =>
        {
            var action = ProjectActionFor(path);
            separator.IsVisible = item.IsVisible = action is not null;
            run = action?.Run;
            item.Header = action?.Header;
        };
    }

    private bool InsideProject(string path)
    {
        for (var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)); folder is not null && IsWithinRoot(folder, _inboxDirectory); folder = Path.GetDirectoryName(folder))
            if (ProjectFolder.IsProject(folder)) return true;
        return false;
    }

    /// <summary>A folder with the project's file and an empty note to start writing.</summary>
    private async Task NewProjectAsync()
    {
        var name = (await new TextPromptDialog("Nuevo proyecto", "Nombre del proyecto", "").ShowDialog<string?>(this))?.Trim().TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(name)) return;
        // The folder travels to Windows, which refuses more characters than macOS
        if (name.StartsWith('.') || name.Any(character => character < ' ' || "\\/:*?\"<>|".Contains(character))) { _status.Text = "El nombre tiene caracteres no permitidos."; return; }
        var folder = Path.Combine(Project.HomeIn(_inboxDirectory), name);
        if (Directory.Exists(folder) || File.Exists(folder)) { _status.Text = "Ya existe «" + name + "» en Proyectos."; return; }
        try
        {
            Project.Create(folder);
            var note = Path.Combine(folder, name + ".md");
            File.WriteAllText(note, "# " + name + "\n\n", new UTF8Encoding(false));
            MacAppLog.Info("Proyecto nuevo: " + folder);
            RefreshTreeFolderPath(folder, null);
            RevealIndexedFile(note);
            await RefreshIndexesForPathsAsync(new[] { note }, reportStatus: false);
            _status.Text = "Proyecto «" + name + "» creado. Escribe en su nota y, cuando quieras documentación, botón derecho en la carpeta ▸ Documentalista…";
        }
        catch (Exception ex) { MacAppLog.Warn("Proyecto nuevo: " + ex); _status.Text = "No se pudo crear el proyecto: " + ex.Message; }
    }

    private void MakeProject(string folder)
    {
        try
        {
            Project.Create(folder);
            MacAppLog.Info("Carpeta convertida en proyecto: " + folder);
            if (_currentFolderPath is { } current && PathsEqual(folder, current)) ShowCurrentFolder();
            OpenProject(folder);
        }
        catch (Exception ex) { MacAppLog.Warn("Convertir en proyecto: " + ex); _status.Text = "No se pudo convertir en proyecto: " + ex.Message; }
    }

    private void OpenProject(string folder)
    {
        if (_projectWindow is { } open)
        {
            if (PathsEqual(open.Folder, folder))
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return;
            }
            open.Close();
        }
        try
        {
            var window = _projectWindow = new ProjectWindow(new ProjectHost
            {
                Index = Catalog,
                Places = () => new ProjectPlaces(_machineSettings.Roots, _inboxDirectory),
                CreateClient = () => CreateAiClientAsync(AiTasks.Projects),
                UsesLocalModel = () => AiClientFactory.UsesLocalModel(ToAiSettings(), AiTasks.Projects),
                OpenServer = OpenMeaningServer,
                Groups = () => _config.BaseGroups,
                GroupsByName = GroupsByName,
                LinkTo = path => DocLinks.Url(Relations, path),
                SettleEdits = SettleEditsInAsync,
                Show = path => { BringToFront(); RevealIndexedFile(path); },
                Ask = files => { BringToFront(); return AskFilesAsync(files); },
                Archive = CloseProjectAsync,
            }, Project.Load(folder));
            window.Closed += (_, _) => { if (ReferenceEquals(_projectWindow, window)) _projectWindow = null; };
            // No owner: an owned window stays in front, and it would cover the document asked for
            window.Show();
        }
        catch (Exception ex) { MacAppLog.Warn("Abrir el proyecto: " + ex); _status.Text = "No se pudo abrir el proyecto: " + ex.Message; }
    }

    /// <summary>Finished with it: its folder goes, whole, to the base the user chooses. It is still a project, so it can be brought back.</summary>
    private async Task CloseProjectAsync(string folder, Window owner)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (!CanTransferPath(folder)) { _status.Text = "Esa carpeta no se puede mover."; return; }
        var target = await new DestinationFolderDialog(Array.Empty<FolderSuggestion>(), _config.FavoriteFolders, _config.RecentFolders, "Cerrar «" + name + "»: archivarlo en…",
            _config.Bases.Select(definition => definition.BaseRoot), ToggleFavoritePath).ShowDialog<string?>(owner);
        if (target is null) return;
        if (IsWithinRoot(target, _inboxDirectory))
        {
            await ConfirmDialog.AskAsync(owner, "Cerrar proyecto", "Esa carpeta está en el Inbox. Para cerrar el proyecto, elige una carpeta de una base.", "Entendido");
            return;
        }
        _projectWindow?.Close();
        BringToFront();
        if (await TransferPathsToFolderAsync(new[] { folder }, target, move: true) == 0) return; // it has said why
        MacAppLog.Info("Proyecto cerrado: " + folder + " → " + target);
        _status.Text = "Proyecto «" + name + "» cerrado y archivado en «" + target + "». Para volver a él: botón derecho en su carpeta ▸ Reabrir proyecto.";
    }

    /// <summary>Back to the Inbox, where it can be worked on, and open.</summary>
    private async Task ReopenProjectAsync(string folder)
    {
        try
        {
            var home = Project.HomeIn(_inboxDirectory);
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            if (Directory.Exists(Path.Combine(home, name))) { _status.Text = "Ya hay un proyecto «" + name + "» en el Inbox: cámbiale el nombre a uno de los dos."; return; }
            Directory.CreateDirectory(home);
            if (await TransferPathsToFolderAsync(new[] { folder }, home, move: true) == 0) return;
            OpenProject(Path.Combine(home, name));
        }
        catch (Exception ex) { MacAppLog.Warn("Reabrir el proyecto: " + ex); _status.Text = "No se pudo reabrir el proyecto: " + ex.Message; }
    }

    /// <summary>The server that searches by meaning: the same one, with the same password, as «Verificar cambios» asks. Asks the Keychain.</summary>
    private MeaningServer? OpenMeaningServer() => MeaningServer.For(_machineSettings.VerifyServer, () => _aiSecrets.Get(VerifyServer.PasswordSecret));

    /// <summary>The groups with the names of their bases, which is all the server knows of a base.</summary>
    private List<(string Name, List<string> Bases)> GroupsByName() => _config.BaseGroups.Select(group => (group.Name, BasesOf(group).Select(definition => definition.Name).ToList())).ToList();

    private async Task ConfigureMeaningBasesAsync()
    {
        MeaningServer? server;
        try { server = await Task.Run(OpenMeaningServer); }
        catch (Exception ex) { _status.Text = "No se pudo consultar el Llavero: " + ex.Message; return; }
        if (server is null) { _status.Text = "Pon antes la dirección y la contraseña del servidor en Ajustes ▸ Servidor de Scrinium…"; return; }
        await new MeaningBasesWindow(server, GroupsByName()).ShowDialog(this);
    }

    /// <summary>Offers to save what is being written in a project before it is read; without it, what is read is what was saved. False = stop.</summary>
    private async Task<bool> SettleEditsInAsync(string folder, Window owner)
    {
        if (!IsInlineEditing || !_editorDirty || !FileOps.IsSameOrInside(_editorPath, folder)) return true;
        var choice = await new UnsavedEditDialog(Path.GetFileName(_editorPath!), canStay: true, discardLabel: "Seguir con lo guardado").ShowDialog<UnsavedEditChoice?>(owner);
        return choice == UnsavedEditChoice.Discard || choice == UnsavedEditChoice.Save && await SaveInlineEditorAsync();
    }
}
