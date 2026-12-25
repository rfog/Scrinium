using Scrinium.Search.Searching;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Anaquel.Mac;

internal sealed record DestinationFolderOption(string Path, string Detail, string SearchKey = "", int Rank = 3);

internal sealed class DestinationFolderDialog : Window
{
    private readonly ListBox _folders = new() { MinHeight = 220, MaxHeight = 420 };
    private readonly TextBox _filter = new() { PlaceholderText = "Filtrar por nombre o ruta…" };
    private readonly TextBlock _count = new() { Opacity = 0.7 };
    private readonly List<DestinationFolderOption> _highlighted = new();
    private readonly HashSet<string> _favorites = new(PathSemantics.Comparer);
    private readonly CancellationTokenSource _scanCancellation = new();
    private IReadOnlyList<MacFolderEntry> _catalog = Array.Empty<MacFolderEntry>();
    private DestinationFolderOption[] _allOptions = Array.Empty<DestinationFolderOption>();
    private bool _catalogLoaded;

    public DestinationFolderDialog(IEnumerable<FolderSuggestion> suggestions, IEnumerable<string> favoriteFolders, IEnumerable<string> recentFolders,
        string title, IEnumerable<string>? managedRoots = null, Action<string>? toggleFavorite = null)
    {
        var suggestedFolders = suggestions.ToArray();
        Title = title;
        Width = 660;
        SizeToContent = SizeToContent.Height;
        MinHeight = 300;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var options = new List<DestinationFolderOption>();
        var seen = new HashSet<string>(PathSemantics.Comparer);
        var suggestionRank = 0;
        var favoriteRank = 1_000;
        var recentRank = 2_000;
        foreach (var suggestion in suggestedFolders)
        {
            if (Directory.Exists(suggestion.Folder) && seen.Add(Path.GetFullPath(suggestion.Folder)))
            {
                var examples = suggestion.Examples.Count == 0 ? "" : "Ejemplos: " + string.Join(", ", suggestion.Examples);
                options.Add(new DestinationFolderOption(suggestion.Folder, $"Sugerida por similitud · {suggestion.Count} documento(s) · {examples}", SearchKey(suggestion.Folder), suggestionRank++));
            }
        }
        foreach (var folder in favoriteFolders)
        {
            if (Directory.Exists(folder)) _favorites.Add(Path.GetFullPath(folder));
            if (Directory.Exists(folder) && seen.Add(Path.GetFullPath(folder)))
                options.Add(new DestinationFolderOption(folder, "Carpeta favorita", SearchKey(folder), favoriteRank++));
        }
        foreach (var folder in recentFolders)
        {
            if (Directory.Exists(folder) && seen.Add(Path.GetFullPath(folder)))
                options.Add(new DestinationFolderOption(folder, "Destino reciente", SearchKey(folder), recentRank++));
        }
        _highlighted.AddRange(options.Where(option => option.Rank != 1_000));
        RebuildOptions();
        _folders.ItemsSource = _allOptions;
        // Avalonia may build the template with no item while the list is refilled
        _folders.ItemTemplate = new FuncDataTemplate<DestinationFolderOption>((option, _) => new StackPanel
        {
            Spacing = 3,
            Margin = new Avalonia.Thickness(4, 6),
            Children =
            {
                new TextBlock { Text = option?.Path ?? "", TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = option?.Detail ?? "", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7 },
            }
        }, supportsRecycling: false);

        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = options.Count == 0 ? "No hay carpetas favoritas ni recientes." : suggestedFolders.Length > 0
                ? "Carpetas favoritas, recomendadas y usadas recientemente" : "Carpetas favoritas y usadas recientemente",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(_filter);
        panel.Children.Add(_count);
        panel.Children.Add(_folders);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var choose = new Button { Content = "Elegir otra carpeta…" };
        var favorite = new Button { Content = "☆ Añadir a Favoritos", IsEnabled = false };
        var use = new Button { Content = "Usar destino" , IsEnabled = false };
        _folders.SelectionChanged += (_, _) =>
        {
            use.IsEnabled = _folders.SelectedItem is DestinationFolderOption;
            UpdateFavoriteButton(favorite);
        };
        _filter.TextChanged += (_, _) => ApplyFilter();
        _filter.KeyDown += (_, e) =>
        {
            var step = e.Key switch { Avalonia.Input.Key.Down => 1, Avalonia.Input.Key.Up => -1, Avalonia.Input.Key.PageDown => 8, Avalonia.Input.Key.PageUp => -8, _ => 0 };
            if (e.Key == Avalonia.Input.Key.Enter) { AcceptSelection(); e.Handled = true; return; }
            if (step == 0 || _folders.ItemCount == 0) return;
            var next = Math.Clamp(_folders.SelectedIndex + step, 0, _folders.ItemCount - 1);
            _folders.SelectedIndex = next;
            if (_folders.SelectedItem is { } selected) _folders.ScrollIntoView(selected);
            e.Handled = true;
        };
        _folders.DoubleTapped += (_, _) => AcceptSelection();
        favorite.Click += (_, _) =>
        {
            if (_folders.SelectedItem is not DestinationFolderOption selected) return;
            if (_favorites.Contains(selected.Path)) _favorites.Remove(selected.Path);
            else _favorites.Add(Path.GetFullPath(selected.Path));
            toggleFavorite?.Invoke(selected.Path);
            RebuildOptions();
            ApplyFilter();
            var selectedIndex = Enumerable.Range(0, _folders.ItemCount)
                .FirstOrDefault(index => _folders.Items[index] is DestinationFolderOption option && PathSemantics.PathsEqual(option.Path, selected.Path), -1);
            if (selectedIndex >= 0) _folders.SelectedIndex = selectedIndex;
        };
        cancel.Click += (_, _) => Close(null);
        use.Click += (_, _) => AcceptSelection();
        choose.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Elige la carpeta de destino",
            });
            if (MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault() is { } path) Close(path);
        };
        buttons.Children.Add(choose);
        buttons.Children.Add(favorite);
        buttons.Children.Add(cancel);
        buttons.Children.Add(use);
        panel.Children.Add(buttons);
        Content = panel;
        Closed += (_, _) => _scanCancellation.Cancel();
        _catalogLoaded = managedRoots is null;
        _count.Text = managedRoots is null ? $"{options.Count} carpetas favoritas, sugeridas o recientes" : "Cargando carpetas…";
        Opened += (_, _) => _filter.Focus();
        if (managedRoots is not null) _ = LoadCatalogAsync(managedRoots.ToArray());
    }

    private static string SearchKey(string path) => Scrinium.Search.Searching.TermMatcher.Normalize(path);

    private async Task LoadCatalogAsync(string[] roots)
    {
        try
        {
            _catalog = await MacFolderCatalog.ScanAsync(roots, _scanCancellation.Token);
            if (_scanCancellation.IsCancellationRequested) return;
            _catalogLoaded = true;
            await Dispatcher.UIThread.InvokeAsync(() => { RebuildOptions(); ApplyFilter(); });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!_scanCancellation.IsCancellationRequested)
                await Dispatcher.UIThread.InvokeAsync(() => _count.Text = "No se pudo cargar el catálogo de carpetas; usa el selector de macOS.");
        }
    }

    private void ApplyFilter()
    {
        var tokens = SearchKey(_filter.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var ordered = new List<DestinationFolderOption>(400);
        var matchCount = 0;
        foreach (var option in _allOptions)
        {
            if (tokens.Length > 0 && !tokens.All(token => option.SearchKey.Contains(token, StringComparison.Ordinal))) continue;
            matchCount++;
            if (ordered.Count < 400) ordered.Add(option);
        }
        _folders.ItemsSource = ordered;
        _count.Text = !_catalogLoaded && _catalog.Count == 0
            ? "Cargando carpetas…"
            : matchCount > ordered.Count ? $"{ordered.Count} de {matchCount} carpetas" : $"{matchCount} carpetas";
    }

    private void RebuildOptions()
    {
        var all = new Dictionary<string, DestinationFolderOption>(PathSemantics.Comparer);
        foreach (var entry in _catalog)
        {
            var isFavorite = _favorites.Contains(entry.Path);
            all.TryAdd(entry.Path, new DestinationFolderOption(entry.Path,
                isFavorite ? "★ Favorita · " + entry.Context : entry.Context, entry.SearchKey, isFavorite ? 1_000 : 3_000));
        }
        foreach (var path in _favorites)
            if (Directory.Exists(path)) all.TryAdd(path, new DestinationFolderOption(path, "★ Favorita", SearchKey(path), 1_000));
        foreach (var option in _highlighted)
        {
            var isFavorite = _favorites.Contains(option.Path);
            var rank = isFavorite && option.Rank >= 1_000 ? 1_000 : option.Rank;
            var detail = isFavorite && !option.Detail.Contains("Favorita", StringComparison.Ordinal)
                ? "★ Favorita · " + option.Detail
                : option.Detail;
            all[option.Path] = option with { Detail = detail, Rank = rank };
        }
        _allOptions = all.Values
            .OrderBy(option => option.Rank)
            .ThenBy(option => option.SearchKey, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private void UpdateFavoriteButton(Button button)
    {
        if (_folders.SelectedItem is not DestinationFolderOption option)
        {
            button.IsEnabled = false;
            button.Content = "☆ Añadir a Favoritos";
            return;
        }
        var isFavorite = _favorites.Contains(option.Path);
        button.IsEnabled = true;
        button.Content = isFavorite ? "★ Quitar de Favoritos" : "☆ Añadir a Favoritos";
    }

    private void AcceptSelection()
    {
        if (_folders.SelectedItem is DestinationFolderOption option) Close(option.Path);
    }
}
