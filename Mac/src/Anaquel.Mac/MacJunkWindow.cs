using Avalonia.Controls;
using Avalonia.Controls.Templates;
using System.Diagnostics;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>
/// The same tool as in Windows, but here these files belong to the running system: the window says so, and only what is safe on a Mac starts selected.
/// </summary>
internal sealed class MacJunkWindow : Window
{
    private readonly Func<string, bool>? _canRead;
    private readonly Func<IReadOnlyList<string>, Task>? _afterTrash;
    private readonly ListBox _scopes = new();
    private readonly ListBox _files = new();
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _search = new() { Content = "Buscar basura" };
    private readonly Button _selectRecommended = new() { Content = "Seleccionar lo recomendado" };
    private readonly Button _trashSelected = new() { Content = "Enviar a la Papelera" };
    private readonly Button _reveal = new() { Content = "Mostrar en Finder" };
    private List<MacJunkItem> _items = new();
    private bool _busy;

    public MacJunkWindow(IEnumerable<MacJunkScope> scopes, Func<string, bool>? canRead = null, Func<IReadOnlyList<string>, Task>? afterTrash = null)
    {
        _canRead = canRead;
        _afterTrash = afterTrash;
        Title = "Basura de macOS — Scrinium";
        Width = 1080;
        Height = 740;
        MinWidth = 820;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _scopes.ItemsSource = scopes.ToArray();
        _scopes.SelectionMode = SelectionMode.Multiple;
        _scopes.ItemTemplate = new FuncDataTemplate<MacJunkScope>((scope, _) => new StackPanel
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
        _files.ItemTemplate = new FuncDataTemplate<MacJunkItem>((item, _) => new StackPanel
        {
            Spacing = 2,
            Margin = new Avalonia.Thickness(7, 5),
            Children =
            {
                new TextBlock { Text = item is null ? "" : $"{item.Name} · {item.Kind}{(item.Recommended ? "" : " · No recomendado")}", FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = item?.Note ?? "", FontSize = 11, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = item is null ? "" : $"{item.ScopeName} · {item.Folder} · {item.SizeText}", FontSize = 11, Foreground = Avalonia.Media.Brushes.Gray, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            },
        });
        _scopes.SelectionChanged += (_, _) => UpdateButtons();
        _files.SelectionChanged += (_, _) => UpdateButtons();
        _search.Click += async (_, _) => await SearchAsync();
        _selectRecommended.Click += (_, _) => SelectRecommended();
        _trashSelected.Click += async (_, _) => await TrashSelectedAsync();
        _reveal.Click += (_, _) => RevealSelected();

        MacIcons.WithIcon(_search, "Broom");
        MacIcons.WithIcon(_selectRecommended, "CheckAll");
        MacIcons.WithIcon(_trashSelected, "DeleteOutline");
        MacIcons.WithIcon(_reveal, "FolderOpenOutline");
        MacIcons.Describe(_selectRecommended, "Seleccionar solo lo que no hace falta mirar: es lo que sale marcado al terminar de buscar");
        MacIcons.Describe(_trashSelected, "Enviar lo seleccionado a la Papelera, tras confirmarlo");

        var left = new DockPanel { Margin = new Avalonia.Thickness(0, 0, 6, 0) };
        var leftTitle = new TextBlock { Text = "Dónde buscar (⌘-clic para varias)", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(leftTitle, Dock.Top);
        left.Children.Add(leftTitle);
        _search.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        _search.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        DockPanel.SetDock(_search, Dock.Bottom);
        left.Children.Add(_search);
        left.Children.Add(_scopes);

        var right = new DockPanel { Margin = new Avalonia.Thickness(6, 0, 0, 0) };
        var rightTitle = new TextBlock { Text = "Encontrado", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(rightTitle, Dock.Top);
        right.Children.Add(rightTitle);
        var actions = MacIcons.Row(_selectRecommended, _trashSelected, MacIcons.Separator(), _reveal);
        actions.Margin = new Avalonia.Thickness(0, 8, 0, 0);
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
            Text = MacJunkFinder.MacWarning + " " + MacJunkFinder.SyncWarning,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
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
        _status.Text = "Elige dónde buscar y pulsa «Buscar basura». Nada se mueve a la Papelera si no lo confirmas.";
        UpdateButtons();
    }

    private async Task SearchAsync()
    {
        var scopes = _scopes.SelectedItems?.Cast<MacJunkScope>().ToArray() ?? Array.Empty<MacJunkScope>();
        if (scopes.Length == 0) { _status.Text = "Elige al menos una base."; return; }
        _busy = true;
        UpdateButtons();
        _status.Text = "Recorriendo las carpetas…";
        var progress = new Progress<int>(folders => _status.Text = $"Recorriendo las carpetas… {folders:N0} leídas");
        try
        {
            var result = await Task.Run(() => MacJunkFinder.Scan(scopes, forMac: true, _canRead!, progress));
            _items = result.Items.OrderBy(item => item.Recommended ? 0 : 1).ThenBy(item => item.FullPath, StringComparer.Ordinal).ToList();
            _files.ItemsSource = _items;
            SelectRecommended();
            _status.Text = Summary() +
                (result.ForeignDotUnderscore > 0 ? $" {result.ForeignDotUnderscore:N0} ficheros «._» no son de macOS y no se tocan." : "") +
                (result.Problems.Count > 0 ? $" {result.Problems.Count:N0} carpetas sin leer: {result.Problems[0]}" : "");
            MacAppLog.Info("Basura de macOS: " + _status.Text);
        }
        catch (Exception ex) { _status.Text = "No se pudo buscar: " + ex.Message; }
        finally { _busy = false; UpdateButtons(); }
    }

    private string Summary()
    {
        if (_items.Count == 0) return "No hay basura de macOS en las carpetas elegidas.";
        var recommended = _items.Where(item => item.Recommended).ToArray();
        return $"{_items.Count:N0} elementos, {SizeFormat.Format(_items.Sum(item => item.Size))}; recomendados {recommended.Length:N0} ({SizeFormat.Format(recommended.Sum(item => item.Size))}).";
    }

    private void SelectRecommended()
    {
        var selected = _files.SelectedItems;
        if (selected is null) return;
        selected.Clear();
        foreach (var item in _items.Where(item => item.Recommended)) selected.Add(item);
    }

    private async Task TrashSelectedAsync()
    {
        var chosen = _files.SelectedItems?.Cast<MacJunkItem>().ToArray() ?? Array.Empty<MacJunkItem>();
        if (chosen.Length == 0) { _status.Text = "Selecciona primero lo que quieres enviar a la Papelera."; return; }

        var detail = $"Tamaño total: {SizeFormat.Format(chosen.Sum(item => item.Size))}.";
        var reviewed = chosen.Count(item => !item.Recommended);
        if (reviewed > 0) detail += $"\n\n{reviewed:N0} no son de los recomendados: pueden ser datos que aún hacen falta, o volverán a aparecer. Mira su nota.";
        detail += "\n\n" + MacJunkFinder.SyncWarning;
        if (await new TrashConfirmationDialog(chosen.Length, detail).ShowDialog<bool>(this) != true) return;

        _busy = true;
        UpdateButtons();
        MacJunkTrashResult result;
        var roots = chosen.Select(item => item.Root).Distinct(PathSemantics.Comparer).ToArray();
        try
        {
            result = await MacJunkFinder.TrashAsync(chosen, async item =>
            {
                await InboxTrashService.TrashManagedPathsAsync(new[] { item.FullPath }, roots);
                return true;
            });
        }
        finally { _busy = false; UpdateButtons(); }

        foreach (var item in result.Removed) _items.Remove(item);
        _files.ItemsSource = null;
        _files.ItemsSource = _items;
        var problems = result.Problems.ToList();
        if (result.Removed.Count > 0 && _afterTrash is not null)
        {
            try { await _afterTrash(result.Removed.Select(item => item.FullPath).ToArray()); }
            catch (Exception ex) { problems.Add("No se pudo actualizar el índice: " + ex.Message); }
        }
        _status.Text = $"{result.Removed.Count:N0} elementos movidos a la Papelera de Finder ({SizeFormat.Format(result.FreedBytes)}). {Summary()}" +
            (problems.Count > 0 ? $" {problems.Count:N0} omitidos: {string.Join(" · ", problems.Take(2))}" : "");
    }

    private void RevealSelected()
    {
        if (_files.SelectedItem is not MacJunkItem item || (!File.Exists(item.FullPath) && !Directory.Exists(item.FullPath))) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add("-R");
            start.ArgumentList.Add(item.FullPath);
            Process.Start(start);
        }
        catch (Exception ex) { _status.Text = "No se pudo mostrar en Finder: " + ex.Message; }
    }

    private void UpdateButtons()
    {
        var selected = _files.SelectedItems?.Count ?? 0;
        _search.IsEnabled = !_busy && (_scopes.SelectedItems?.Count ?? 0) > 0;
        _selectRecommended.IsEnabled = !_busy && _items.Count > 0;
        _trashSelected.IsEnabled = !_busy && selected > 0;
        _reveal.IsEnabled = !_busy && selected == 1;
        _scopes.IsEnabled = !_busy;
    }
}
