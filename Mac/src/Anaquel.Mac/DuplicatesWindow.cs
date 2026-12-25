using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using System.Diagnostics;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

internal sealed class DuplicatesWindow : Window
{
    private readonly DuplicateService _service;
    private readonly Func<string, bool>? _canReadSource;
    private readonly Func<IReadOnlyList<string>, Task>? _afterTrash;
    private readonly ListBox _scopes = new();
    private readonly ListBox _files = new();
    private readonly TextBox _minimumKb = new() { Text = "1", Width = 70 };
    private readonly CheckBox _showAllowed = new() { Content = "Mostrar también las copias marcadas como intencionadas" };
    private readonly ComboBox _keepRule = new() { Width = 230, SelectedIndex = 0 };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _search = new() { Content = "Buscar duplicados" };
    private readonly Button _selectExtras = new() { Content = "Seleccionar copias sobrantes" };
    private readonly Button _allow = new() { Content = "Marcar como intencionadas" };
    private readonly Button _disallow = new() { Content = "Quitar marca" };
    private readonly Button _reveal = new() { Content = "Mostrar en Finder" };
    private readonly Button _open = new() { Content = "Abrir" };
    private readonly Button _trashSelected = new() { Content = "Enviar sobrantes a la Papelera" };
    private readonly Button _near = new() { Content = "Casi iguales…" };
    private readonly string _dataDirectory;
    private IReadOnlyList<DuplicateScope> _lastScopes = Array.Empty<DuplicateScope>();
    private DuplicateSearchResult? _lastResult;
    private bool _busy;

    public DuplicatesWindow(string dataDirectory, IEnumerable<DuplicateScope> scopes, Func<string, bool>? canReadSource = null,
        Func<IReadOnlyList<string>, Task>? afterTrash = null)
    {
        _service = new DuplicateService(dataDirectory);
        _dataDirectory = dataDirectory;
        _canReadSource = canReadSource;
        _afterTrash = afterTrash;
        Title = "Duplicados — Scrinium";
        Width = 1080;
        Height = 740;
        MinWidth = 820;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _scopes.ItemsSource = scopes.ToArray();
        _scopes.SelectionMode = SelectionMode.Multiple;
        _scopes.ItemTemplate = new FuncDataTemplate<DuplicateScope>((scope, _) => new StackPanel
        {
            Spacing = 2,
            Margin = new Avalonia.Thickness(6),
            Children =
            {
                new TextBlock { Text = scope?.Name ?? "", FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = scope?.Root ?? "", FontSize = 11, Foreground = Avalonia.Media.Brushes.Gray, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            },
        });
        _files.SelectionMode = SelectionMode.Multiple;
        _files.ItemTemplate = new FuncDataTemplate<DuplicateFile>((item, _) => new StackPanel
        {
            Spacing = 2,
            Margin = new Avalonia.Thickness(7, 5),
            Children =
            {
                new TextBlock { Text = item is null ? "" : $"{item.GroupTitle}{(item.IsAllowed ? " · Permitida" : "")} ", FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = item is null ? "" : $"{item.Name} — {item.FullPath}", FontSize = 11, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = item is null ? "" : $"{item.ScopeName} · {item.SizeText}", FontSize = 11, Foreground = Avalonia.Media.Brushes.Gray },
            },
        });
        _keepRule.Items.Add("Conservar la más antigua");
        _keepRule.Items.Add("Conservar la más reciente");
        _keepRule.Items.Add("Conservar la ruta más corta");
        _keepRule.SelectedIndex = 0;
        _scopes.SelectionChanged += (_, _) => UpdateButtons();
        _files.SelectionChanged += (_, _) => UpdateButtons();
        _showAllowed.IsCheckedChanged += async (_, _) => { if (_lastScopes.Count > 0 && !_busy) await SearchAsync(_lastScopes); };
        _search.Click += async (_, _) => await SearchSelectedAsync();
        _selectExtras.Click += (_, _) => SelectExtras();
        _allow.Click += async (_, _) => await SetAllowedAsync(true);
        _disallow.Click += async (_, _) => await SetAllowedAsync(false);
        _reveal.Click += (_, _) => RevealSelected();
        _open.Click += (_, _) => OpenSelected();
        _trashSelected.Click += async (_, _) => await TrashSelectedAsync();
        ToolTip.SetTip(_near, "Documentos con casi el mismo texto (otro nombre, retocados, otro formato, escaneados otra vez), a partir del texto que guardan los índices");
        _near.Click += async (_, _) =>
            await new NearDuplicatesWindow(_dataDirectory, (_scopes.ItemsSource as IEnumerable<DuplicateScope>)?.ToArray() ?? Array.Empty<DuplicateScope>(), _afterTrash)
                .ShowDialog(this);

        MacIcons.WithIcon(_search, "ContentDuplicate");
        MacIcons.WithIcon(_near, "FileCompare");
        MacIcons.WithIcon(_selectExtras, "CheckAll");
        MacIcons.WithIcon(_trashSelected, "DeleteOutline");
        MacIcons.WithIcon(_allow, "CheckboxMarkedCircleOutline");
        MacIcons.WithIcon(_disallow, "CloseCircleOutline");
        MacIcons.WithIcon(_reveal, "FolderOpenOutline");
        MacIcons.WithIcon(_open, "OpenInNew");
        ToolTip.SetTip(_selectExtras, "Seleccionar en cada grupo todas las copias menos la que se conserva");
        MacIcons.Describe(_allow, "Copias queridas (versiones de un texto, copias a propósito): dejan de aparecer aquí");
        MacIcons.Describe(_trashSelected, "Enviar los ficheros seleccionados a la Papelera, tras confirmarlo");

        // As in Anaquel for Windows: what to search under the indexes, what to do with the copies under the results
        var left = new DockPanel { Margin = new Avalonia.Thickness(0, 0, 6, 0) };
        var leftTitle = new TextBlock { Text = "Dónde buscar (⌘-clic para varias)", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(leftTitle, Dock.Top);
        left.Children.Add(leftTitle);
        var searchOptions = new StackPanel { Spacing = 8, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        var minimum = MacIcons.Row(new TextBlock { Text = "Tamaño mínimo (KB):", VerticalAlignment = VerticalAlignment.Center }, _minimumKb);
        _showAllowed.Content = "Mostrar también las intencionadas";
        _search.HorizontalAlignment = _near.HorizontalAlignment = HorizontalAlignment.Stretch;
        searchOptions.Children.Add(minimum);
        searchOptions.Children.Add(_showAllowed);
        searchOptions.Children.Add(_search);
        searchOptions.Children.Add(_near);
        DockPanel.SetDock(searchOptions, Dock.Bottom);
        left.Children.Add(searchOptions);
        left.Children.Add(_scopes);
        var right = new DockPanel { Margin = new Avalonia.Thickness(6, 0, 0, 0) };
        var rightTitle = new TextBlock { Text = "Coincidencias exactas", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(rightTitle, Dock.Top);
        right.Children.Add(rightTitle);
        var actions = new StackPanel { Spacing = 6, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        actions.Children.Add(MacIcons.Row(new TextBlock { Text = "Al seleccionar sobrantes:", VerticalAlignment = VerticalAlignment.Center }, _keepRule, _selectExtras, _trashSelected));
        actions.Children.Add(MacIcons.Row(_allow, _disallow, MacIcons.Separator(), _reveal, _open));
        DockPanel.SetDock(actions, Dock.Bottom);
        right.Children.Add(actions);
        right.Children.Add(_files);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("280, 5, *") };
        body.Children.Add(left);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ShowsPreview = true };
        Grid.SetColumn(splitter, 1);
        body.Children.Add(splitter);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        var root = new DockPanel { Margin = new Avalonia.Thickness(14) };
        var header = new TextBlock
        {
            Text = "Se agrupa por tamaño y SHA-256 del último índice. Actualiza los índices antes de buscar. La búsqueda es de solo lectura; puedes marcar copias intencionadas o enviar sobrantes a la Papelera tras confirmarlo.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Avalonia.Thickness(0, 0, 0, 12),
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new Avalonia.Thickness(0, 10, 0, 0);
        _status.Opacity = 0.75;
        root.Children.Add(_status);
        root.Children.Add(body);
        Content = root;
        _status.Text = "Selecciona uno o más índices y pulsa «Buscar duplicados». Los archivos solo se mueven a la Papelera si lo confirmas.";
        UpdateButtons();
    }

    private async Task SearchSelectedAsync()
    {
        var scopes = _scopes.SelectedItems?.Cast<DuplicateScope>().ToArray() ?? Array.Empty<DuplicateScope>();
        if (scopes.Length == 0) { _status.Text = "Selecciona al menos un índice."; return; }
        if (!long.TryParse(_minimumKb.Text, out var minKb) || minKb < 0 || minKb > long.MaxValue / 1024)
        {
            _status.Text = "El tamaño mínimo debe ser un entero de KB mayor o igual que cero.";
            return;
        }
        _minimumKb.Tag = minKb;
        await SearchAsync(scopes);
    }

    private async Task SearchAsync(IReadOnlyList<DuplicateScope> scopes)
    {
        _busy = true;
        UpdateButtons();
        _status.Text = "Leyendo los índices y comprobando que las entradas sigan vigentes…";
        try
        {
            var minKb = _minimumKb.Tag is long value ? value : 1;
            var showAllowed = _showAllowed.IsChecked == true;
            var result = await Task.Run(() => _service.Find(scopes, minKb * 1024, showAllowed, CancellationToken.None, _canReadSource));
            _lastScopes = scopes;
            _lastResult = result;
            _files.ItemsSource = result.Files;
            var groups = result.Files.Select(item => item.GroupKey).Distinct(StringComparer.Ordinal).Count();
            _status.Text = groups == 0
                ? "No hay duplicados exactos en los índices seleccionados."
                : $"{groups:N0} grupos · {result.Files.Count:N0} archivos · espacio recuperable estimado: {FormatSize(result.WastedBytes)}.";
            if (result.StaleFiles > 0) _status.Text += $" Se omitieron {result.StaleFiles:N0} entradas desactualizadas; actualiza los índices.";
            if (result.UnreadableFiles > 0) _status.Text += $" Se omitieron {result.UnreadableFiles:N0} archivos cloud sin permiso de lectura.";
        }
        catch (Exception ex) { _status.Text = "No se pudieron buscar duplicados: " + ex.Message; }
        finally { _busy = false; UpdateButtons(); }
    }

    private void SelectExtras()
    {
        if (_lastResult is null) return;
        var selectedItems = _files.SelectedItems;
        if (selectedItems is null) return;
        selectedItems.Clear();
        var keepRule = _keepRule.SelectedIndex;
        foreach (var group in _lastResult.Files.GroupBy(item => item.GroupKey, StringComparer.Ordinal))
        {
            var files = group.ToArray();
            var keep = keepRule == 1
                ? files.OrderByDescending(item => item.ModifiedUtcTicks).First()
                : keepRule == 2
                    ? files.OrderBy(item => item.FullPath.Length).ThenBy(item => item.FullPath, StringComparer.Ordinal).First()
                    : files.OrderBy(item => item.ModifiedUtcTicks).First();
            foreach (var file in files.Where(item => !ReferenceEquals(item, keep) && !item.IsAllowed)) selectedItems.Add(file);
        }
        _status.Text = $"Seleccionadas {selectedItems.Count:N0} copias sobrantes. Esta herramienta no las elimina ni mueve.";
    }

    private async Task TrashSelectedAsync()
    {
        var chosen = _files.SelectedItems?.Cast<DuplicateFile>().ToArray() ?? Array.Empty<DuplicateFile>();
        if (chosen.Length == 0 || _lastResult is null || _lastScopes.Count == 0)
        {
            _status.Text = "Selecciona las copias sobrantes que quieres enviar a la Papelera.";
            return;
        }

        var allGroups = _lastResult.Files.GroupBy(item => item.GroupKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        if (!DuplicateService.SelectionLeavesCurrentCopy(_lastResult.Files, chosen, out var emptyGroup))
        {
            _status.Text = $"No se puede enviar a la Papelera: deja al menos una copia de «{emptyGroup}» en cada grupo.";
            return;
        }

        var protectedSelection = chosen.Where(item => item.IsAllowed).ToArray();
        if (protectedSelection.Length > 0)
        {
            _status.Text = "Las copias marcadas como intencionadas no se envían a la Papelera. Quita su selección y vuelve a intentarlo.";
            return;
        }

        var roots = _lastScopes.Select(scope => scope.Root).Distinct(PathSemantics.Comparer).ToArray();
        IReadOnlyList<string> prepared;
        try { prepared = InboxTrashService.PrepareManagedTrashPaths(chosen.Select(item => item.FullPath), roots); }
        catch (Exception ex) { _status.Text = "No se pudo preparar la selección: " + ex.Message; return; }

        var eligible = new List<DuplicateFile>();
        var skipped = new List<string>();
        foreach (var item in chosen)
        {
            if (!prepared.Contains(item.FullPath, PathSemantics.Comparer))
            {
                skipped.Add($"{item.Name}: la ruta ya no está disponible");
                continue;
            }
            if (_service.IsCurrentForTrash(item, _canReadSource, out var reason)) eligible.Add(item);
            else skipped.Add($"{item.Name}: {reason}");
        }
        if (eligible.Count == 0)
        {
            _status.Text = "No se movió ningún archivo. " + string.Join(" · ", skipped.Take(2));
            return;
        }

        var estimate = eligible.Sum(item => item.Size);
        var detail = $"Tamaño total aproximado: {FormatSize(estimate)}. Se conservará al menos una copia actual de cada grupo.";
        if (await new TrashConfirmationDialog(eligible.Count, detail).ShowDialog<bool>(this) != true) return;

        _busy = true;
        UpdateButtons();
        var trashed = new List<string>();
        var scheduled = new HashSet<DuplicateFile>(eligible);
        try
        {
            foreach (var item in eligible)
            {
                if (!scheduled.Contains(item)) continue;
                var groupMembers = allGroups[item.GroupKey];
                var keeper = groupMembers
                    .Where(member => !PathSemantics.PathsEqual(member.FullPath, item.FullPath) && !trashed.Contains(member.FullPath, PathSemantics.Comparer))
                    .OrderBy(member => scheduled.Contains(member) ? 1 : 0)
                    .FirstOrDefault(member => _service.IsCurrentForTrash(member, _canReadSource, out _));
                if (keeper is null)
                {
                    scheduled.Remove(item);
                    skipped.Add($"{item.Name}: no queda otra copia actual que conservar");
                    continue;
                }
                if (scheduled.Contains(keeper)) scheduled.Remove(keeper);
                if (!_service.IsCurrentForTrash(item, _canReadSource, out var currentReason))
                {
                    scheduled.Remove(item);
                    skipped.Add($"{item.Name}: {currentReason}");
                    continue;
                }

                try
                {
                    await InboxTrashService.TrashManagedPathsAsync(new[] { item.FullPath }, roots);
                    trashed.Add(item.FullPath);
                }
                catch (Exception ex)
                {
                    scheduled.Remove(item);
                    skipped.Add($"{item.Name}: {ex.Message}");
                }
            }
        }
        finally { _busy = false; UpdateButtons(); }

        if (trashed.Count > 0 && _afterTrash is not null)
        {
            try { await _afterTrash(trashed); }
            catch (Exception ex) { skipped.Add("No se pudo actualizar el índice: " + ex.Message); }
        }

        await SearchAsync(_lastScopes);
        _status.Text = $"{trashed.Count:N0} archivo(s) movidos a la Papelera de Finder." +
            (skipped.Count == 0 ? " " : $" {skipped.Count:N0} omitido(s): {string.Join(" · ", skipped.Take(2))}. ") + _status.Text;
    }

    private async Task SetAllowedAsync(bool allowed)
    {
        var chosen = _files.SelectedItems?.Cast<DuplicateFile>().ToArray() ?? Array.Empty<DuplicateFile>();
        if (chosen.Length == 0) { _status.Text = "Selecciona una o más copias."; return; }
        _busy = true;
        UpdateButtons();
        try
        {
            await Task.Run(() => _service.SetAllowed(chosen, allowed));
            await SearchAsync(_lastScopes);
            _status.Text = $"{chosen.Length:N0} archivos { (allowed ? "marcados como copias intencionadas" : "devueltos a la búsqueda") }. " + _status.Text;
        }
        catch (Exception ex) { _status.Text = "No se pudieron guardar las marcas: " + ex.Message; }
        finally { _busy = false; UpdateButtons(); }
    }

    private void RevealSelected()
    {
        if (_files.SelectedItem is not DuplicateFile item || !File.Exists(item.FullPath)) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add("-R");
            start.ArgumentList.Add(item.FullPath);
            Process.Start(start);
        }
        catch (Exception ex) { _status.Text = "No se pudo mostrar el archivo en Finder: " + ex.Message; }
    }

    private void OpenSelected()
    {
        if (_files.SelectedItem is not DuplicateFile item || !File.Exists(item.FullPath)) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(item.FullPath);
            Process.Start(start);
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir el archivo: " + ex.Message; }
    }

    private void UpdateButtons()
    {
        _search.IsEnabled = !_busy;
        _selectExtras.IsEnabled = !_busy && _lastResult?.Files.Count > 1;
        var selected = _files.SelectedItems?.Cast<DuplicateFile>().ToArray() ?? Array.Empty<DuplicateFile>();
        _allow.IsEnabled = !_busy && selected.Length > 0 && selected.Any(item => !item.IsAllowed);
        _disallow.IsEnabled = !_busy && selected.Length > 0 && selected.Any(item => item.IsAllowed);
        _reveal.IsEnabled = _open.IsEnabled = !_busy && selected.Length == 1 && File.Exists(selected[0].FullPath);
        _trashSelected.IsEnabled = !_busy && selected.Length > 0;
        _scopes.IsEnabled = !_busy;
    }

    private static string FormatSize(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024
        ? $"{bytes / 1024.0:0.#} KB" : bytes < 1024L * 1024 * 1024
            ? $"{bytes / 1048576.0:0.#} MB" : $"{bytes / 1073741824.0:0.##} GB";
}
