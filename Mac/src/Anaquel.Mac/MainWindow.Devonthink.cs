using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Anaquel.Mac;

/// <summary>
/// DEVONthink as one more branch of the folder tree, right under the local Inbox, reached as DeskPanel for macOS does (its MCP server, read-only tools).
/// Databases and groups are browsed in the tree and the list, documents are previewed from their file (read only) and opened in DEVONthink, and the
/// search box searches DEVONthink while one of its branches is selected. No file action of Anaquel (move, rename, OCR…) touches DEVONthink's records.
/// </summary>
internal sealed partial class MainWindow
{
    private sealed record DevonthinkRootTag();
    private sealed record DevonthinkGroupTag(string DatabaseUuid, string DatabaseName, string GroupUuid, string Title);

    private TreeViewItem? _devonthinkNode;
    private DevonthinkGroupTag? _devonthinkListed; // the group whose content the list shows (null = the databases)
    private readonly Dictionary<string, string> _devonthinkFiles = new(StringComparer.Ordinal);
    private CancellationTokenSource? _devonthinkCts;
    private bool _devonthinkAsked; // asked this session whether to open DEVONthink: do not ask again on every click
    private bool _devonthinkSearchShown; // the list holds search results: each row says where the record is

    private bool IsDevonthinkTreeSelected => _tree.SelectedItem is TreeViewItem { Tag: DevonthinkRootTag or DevonthinkGroupTag };

    /// <summary>The «DEVONthink» root with its databases; null when it is switched off or DEVONthink is not installed.</summary>
    private TreeViewItem? CreateDevonthinkTreeNode()
    {
        _devonthinkNode = null;
        if (!_config.Devonthink.Enabled || !MacDevonthinkService.IsInstalled) return null;
        var node = new TreeViewItem { Header = "DEVONthink", Tag = new DevonthinkRootTag() };
        FillDevonthinkDatabases(node);
        node.Expanded += async (_, _) =>
        {
            if (_config.Devonthink.Databases.Count == 0) await LoadDevonthinkDatabasesAsync(node);
        };
        _devonthinkNode = node;
        return node;
    }

    private void FillDevonthinkDatabases(TreeViewItem root)
    {
        root.Items.Clear();
        var databases = _config.Devonthink.Databases.Where(database => database.Show && database.RootUuid.Length > 0).ToList();
        if (_config.Devonthink.Databases.Count == 0)
        {
            root.Items.Add(new TreeViewItem { Header = "…" }); // read when the branch opens
            return;
        }
        foreach (var database in databases)
            root.Items.Add(CreateDevonthinkGroupNode(new DevonthinkGroupTag(database.Uuid, database.Name, database.RootUuid, database.Name)));
    }

    private TreeViewItem CreateDevonthinkGroupNode(DevonthinkGroupTag tag)
    {
        var node = new TreeViewItem { Header = tag.Title, Tag = tag };
        node.Items.Add(new TreeViewItem { Header = "…" });
        var filled = false;
        node.Expanded += async (_, _) =>
        {
            if (filled) return;
            filled = true;
            var children = await RunDevonthinkAsync((settings, token, ct) => MacDevonthinkService.ChildrenAsync(settings, token, tag.GroupUuid, ct));
            node.Items.Clear();
            if (children is null) { filled = false; node.Items.Add(new TreeViewItem { Header = "…" }); return; }
            foreach (var group in children.Where(item => item.IsGroup))
                node.Items.Add(CreateDevonthinkGroupNode(new DevonthinkGroupTag(tag.DatabaseUuid, tag.DatabaseName, group.Uuid, group.Name)));
        };
        return node;
    }

    /// <summary>Reads the open databases into the settings (all shown) and fills the branch with them.</summary>
    private async Task<bool> LoadDevonthinkDatabasesAsync(TreeViewItem root)
    {
        var databases = await RunDevonthinkAsync(MacDevonthinkService.ReadDatabasesAsync);
        if (databases is null) return false;
        _config.Devonthink.Databases = databases;
        SaveConfig(synchronizeSharedProfile: false);
        FillDevonthinkDatabases(root);
        return true;
    }

    /// <summary>A DEVONthink branch was selected in the tree: its content goes to the list.</summary>
    private async Task ShowDevonthinkTreeNodeAsync(TreeViewItem node)
    {
        _showingFavoritesRoot = false;
        _folderListLoadCts?.Cancel();
        _searchCancellation?.Cancel();
        _currentFolderPath = null;
        _currentDefinition = null;
        SetSearchScopeContext(null);
        _favoriteButton.IsEnabled = false;
        _removeSavedSearchButton.IsEnabled = false;
        _renameSavedSearchButton.IsEnabled = false;
        _removeBaseButton.IsEnabled = false;
        UpdateNavigationButtons();
        if (node.Tag is DevonthinkGroupTag group)
        {
            await ListDevonthinkGroupAsync(group);
            return;
        }
        if (_config.Devonthink.Databases.Count == 0 && !await LoadDevonthinkDatabasesAsync(node)) return;
        _devonthinkListed = null;
        _devonthinkSearchShown = false;
        _items.ItemsSource = _config.Devonthink.Databases.Where(database => database.Show && database.RootUuid.Length > 0)
            .Select(database => new DevonthinkItem(database.RootUuid, database.Name, "group", "Base de datos", DateTime.MinValue, database.Uuid, database.Name, "/"))
            .ToArray();
        _location.Text = "DEVONthink";
        _preview.Text = "Elige una base de datos de DEVONthink. La búsqueda de arriba busca en DEVONthink mientras esta rama está seleccionada.";
        _previewHost.Content = _preview;
        _status.Text = $"DEVONthink: {_items.ItemCount} bases de datos.";
    }

    private async Task ListDevonthinkGroupAsync(DevonthinkGroupTag group)
    {
        _status.Text = $"Leyendo «{group.Title}» en DEVONthink…";
        var children = await RunDevonthinkAsync((settings, token, ct) => MacDevonthinkService.ChildrenAsync(settings, token, group.GroupUuid, ct));
        if (children is null) return;
        _devonthinkListed = group;
        _devonthinkSearchShown = false;
        _items.ItemsSource = children;
        _location.Text = group.Title == group.DatabaseName ? $"DEVONthink › {group.DatabaseName}" : $"DEVONthink › {group.DatabaseName} › {group.Title}";
        _preview.Text = children.Count == 0 ? "Este grupo de DEVONthink está vacío." : "Selecciona un documento para verlo. Doble clic: entrar en un grupo o abrir el documento en DEVONthink.";
        _previewHost.Content = _preview;
        _status.Text = $"DEVONthink: {children.Count(item => item.IsGroup)} grupos y {children.Count(item => !item.IsGroup)} documentos.";
    }

    /// <summary>Double clic or Intro on a record: into a group, or the document in DEVONthink.</summary>
    private void OpenDevonthinkItem(DevonthinkItem item)
    {
        if (item.IsGroup)
        {
            _ = ListDevonthinkGroupAsync(new DevonthinkGroupTag(item.DatabaseUuid, item.DatabaseName, item.Uuid, item.Name));
            return;
        }
        try
        {
            MacDevonthinkService.Open(item);
            _status.Text = $"«{item.Name}» abierto en DEVONthink.";
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir en DEVONthink: " + ex.Message; }
    }

    /// <summary>The file of a DEVONthink document, as an entry the usual preview shows (read only); null when there is none.</summary>
    private async Task<FileEntry?> DevonthinkPreviewEntryAsync(DevonthinkItem item)
    {
        if (!_devonthinkFiles.TryGetValue(item.Uuid, out var path) || !File.Exists(path))
        {
            path = await RunDevonthinkAsync((settings, token, ct) => MacDevonthinkService.FilePathAsync(settings, token, item.Uuid, ct), quiet: true);
            if (path is null) return null;
            _devonthinkFiles[item.Uuid] = path;
        }
        return FileEntry.File(path);
    }

    /// <summary>The search box while a DEVONthink branch is selected: DEVONthink's own search, in the database or group shown.</summary>
    private async Task SearchDevonthinkAsync(string query)
    {
        var scope = _devonthinkListed;
        _status.Text = $"Buscando «{query}» en DEVONthink…";
        var result = await RunDevonthinkAsync((settings, token, ct) => MacDevonthinkService.SearchAsync(settings, token, query,
            scope?.DatabaseUuid, scope is null || scope.GroupUuid == RootUuidOf(scope.DatabaseUuid) ? null : scope.GroupUuid, ct));
        if (result is null) return;
        _devonthinkSearchShown = true;
        _items.ItemsSource = result.Items;
        var where = scope is null ? "todas las bases" : scope.Title;
        _location.Text = $"DEVONthink › búsqueda en {where}";
        _preview.Text = result.Items.Count == 0 ? "DEVONthink no encontró nada." : "Selecciona un resultado para verlo; doble clic lo abre en DEVONthink.";
        _previewHost.Content = _preview;
        _status.Text = $"DEVONthink: {result.Items.Count} resultados" + (result.Total > result.Items.Count ? $" de {result.Total}" : "") +
                       $" para «{query}» en {where}.";
    }

    private string? RootUuidOf(string databaseUuid) => _config.Devonthink.Databases.FirstOrDefault(database => database.Uuid == databaseUuid)?.RootUuid;

    private ContextMenu CreateDevonthinkItemMenu(DevonthinkItem item)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = item.IsGroup ? "Entrar en el grupo" : "Abrir en DEVONthink" };
        open.Click += (_, _) => OpenDevonthinkItem(item);
        menu.Items.Add(open);
        if (item.IsGroup)
        {
            var reveal = new MenuItem { Header = "Mostrar en DEVONthink" };
            reveal.Click += (_, _) => { try { MacDevonthinkService.Open(item); } catch (Exception ex) { _status.Text = ex.Message; } };
            menu.Items.Add(reveal);
        }
        var link = new MenuItem { Header = "Copiar enlace de DEVONthink" };
        link.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(item.ItemUrl);
            _status.Text = "Enlace copiado: " + item.ItemUrl;
        };
        menu.Items.Add(link);
        return menu;
    }

    private Control CreateDevonthinkRow(DevonthinkItem item)
    {
        var details = string.Join(" · ", new[]
        {
            item.Kind == "Base de datos" ? item.Kind : item.IsGroup ? (item.Kind.Contains("smart", StringComparison.OrdinalIgnoreCase) ? "Grupo inteligente" : "Grupo") : item.Kind,
            item.Modified == DateTime.MinValue ? "" : item.Modified.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture),
            _devonthinkSearchShown ? item.DatabaseName + (item.Location.Length > 1 ? " " + item.Location : "") : "",
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var name = new TextBlock { Text = item.Name, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        var info = new TextBlock { Text = details, Opacity = 0.6, FontSize = 11, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        var text = new StackPanel { Spacing = 1, Children = { name, info } };
        var row = new DockPanel { Margin = new Avalonia.Thickness(6, 3), LastChildFill = true };
        var icon = CreateFileKindIcon(item.IsGroup, Path.GetExtension(item.Name), 16);
        icon.Margin = new Avalonia.Thickness(0, 0, 8, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);
        ToolTip.SetTip(row, $"{item.Name}\n{item.DatabaseName}{item.Location}");
        return row;
    }

    /// <summary>
    /// One DEVONthink operation with this Mac's settings and token: asks (once per session) before opening DEVONthink if it is closed, gives up after a
    /// minute, and reports failures in the status bar (not with <paramref name="quiet"/>). Null when it could not be done.
    /// </summary>
    private async Task<T?> RunDevonthinkAsync<T>(Func<MacDevonthinkSettings, string?, CancellationToken, Task<T>> operation, bool quiet = false)
    {
        if (!MacDevonthinkService.IsRunning())
        {
            if (_devonthinkAsked && !quiet) { _status.Text = "DEVONthink no está abierto."; return default; }
            if (quiet) return default;
            _devonthinkAsked = true;
            var open = await new MacConfirmDialog("DEVONthink", "DEVONthink no está abierto. ¿Quieres abrirlo ahora para consultarlo desde Scrinium?",
                "Abrir DEVONthink", "Ahora no").ShowDialog<bool>(this);
            if (!open) { _status.Text = "DEVONthink no está abierto."; return default; }
            _status.Text = "Abriendo DEVONthink…";
            if (!await MacDevonthinkService.LaunchAsync()) { _status.Text = "DEVONthink no se abrió."; return default; }
        }
        _devonthinkCts?.Cancel();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        _devonthinkCts = cts;
        try
        {
            var settings = _config.Devonthink;
            var token = settings.Transport == MacDevonthinkSettings.TransportHttp
                ? await Task.Run(() => _aiSecrets.Get(MacDevonthinkService.TokenSecret)) : null;
            return await Task.Run(() => operation(settings, token, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) when (!ReferenceEquals(_devonthinkCts, cts)) { return default; }
        catch (Exception ex)
        {
            MacAppLog.Warn("DEVONthink: " + ex.Message);
            if (!quiet)
                _status.Text = "DEVONthink: " + (ex is OperationCanceledException ? "no respondió en un minuto." : ex.Message) +
                               (_config.Devonthink.Transport == MacDevonthinkSettings.TransportHttp && ex is McpException ? " (Ajustes ▸ DEVONthink…)" : "");
            return default;
        }
        finally { if (ReferenceEquals(_devonthinkCts, cts)) _devonthinkCts = null; }
    }

    private async Task ConfigureDevonthinkAsync()
    {
        string? stored;
        try { stored = await Task.Run(() => _aiSecrets.Get(MacDevonthinkService.TokenSecret)); }
        catch (Exception ex) { _status.Text = "No se pudo consultar el Llavero: " + ex.Message; return; }
        var result = await new DevonthinkSettingsDialog(_config.Devonthink, stored).ShowDialog<DevonthinkSettingsResult?>(this);
        if (result is null) return;
        try
        {
            if (result.RemoveToken) await Task.Run(() => _aiSecrets.Delete(MacDevonthinkService.TokenSecret));
            else if (result.NewToken is not null) await Task.Run(() => _aiSecrets.Set(MacDevonthinkService.TokenSecret, result.NewToken));
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar el token en el Llavero: " + ex.Message; return; }
        _config.Devonthink = result.Settings;
        _devonthinkFiles.Clear();
        _devonthinkAsked = false;
        SaveConfig(synchronizeSharedProfile: false);
        RefreshTree();
        _status.Text = result.Settings.Enabled ? "DEVONthink configurado." : "La rama de DEVONthink queda oculta.";
    }
}

/// <summary>A yes/no question; «no» answers Esc, the main button answers Intro.</summary>
internal sealed class MacConfirmDialog : Window
{
    public MacConfirmDialog(string title, string message, string yesText, string noText)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var no = new Button { Content = noText };
        var yes = new Button { Content = yesText };
        no.Click += (_, _) => Close(false);
        yes.Click += (_, _) => Close(true);
        MacDialogLayout.MarkButtons(no, yes);
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
