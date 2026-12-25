using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Scrinium.Search;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed class NameSearchScope : INotifyPropertyChanged
{
    private bool _selected;
    public IndexDefinition Definition { get; init; } = new();
    public string IndexDirectory { get; init; } = "";
    public bool HasIndex { get; init; }
    public bool IsInbox { get; init; }
    public string Label => Definition.Name + (HasIndex ? "" : "  (sin índice)");
    public string Info => HasIndex ? Definition.BaseRoot : "Crea primero el índice de esta base.";
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record NameSearchHit(string Name, string Folder, string BaseName, string FullPath);

/// <summary>Fast, debounced filename/path search over the current path inventory of selected indexes.</summary>
internal sealed class NameSearchWindow : Window
{
    private const int MaxResults = 2000;

    private readonly List<NameSearchScope> _scopes;
    private readonly Action<string> _openFile;
    private readonly TextBox _query = new() { PlaceholderText = "Parte del nombre o de la ruta; varias palabras deben aparecer" };
    private readonly ListBox _scopeList = new();
    private readonly ListBox _results = new();
    private readonly TextBlock _status = new() { Text = "Escribe parte del nombre." };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private CancellationTokenSource? _searchCts;

    public string? ChosenPath { get; private set; }

    public NameSearchWindow(IEnumerable<IndexDefinition> definitions, Func<IndexDefinition, string> indexDirectory,
        string inboxDirectory, Action<string> openFile)
    {
        _openFile = openFile;
        _scopes = new List<NameSearchScope>();
        if (Directory.Exists(inboxDirectory))
        {
            _scopes.Add(new NameSearchScope
            {
                Definition = new IndexDefinition { Name = "Inbox", BaseRoot = Path.GetFullPath(inboxDirectory), PortableId = "{Inbox}" },
                HasIndex = true,
                IsInbox = true,
            });
        }
        _scopes.AddRange(definitions.Select(definition =>
        {
            var path = indexDirectory(definition);
            return new NameSearchScope
            {
                Definition = definition,
                IndexDirectory = path,
                HasIndex = HasUsableIndex(path),
            };
        }));
        foreach (var scope in _scopes)
        {
            scope.Selected = scope.HasIndex;
            scope.PropertyChanged += (_, _) => RestartSearch();
        }

        Title = "Buscar por nombre de fichero";
        Width = 900;
        Height = 620;
        MinWidth = 650;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _scopeList.ItemsSource = _scopes;
        _scopeList.ItemTemplate = new FuncDataTemplate<NameSearchScope>((scope, _) =>
        {
            if (scope is null) return new TextBlock();
            var checkbox = new CheckBox { IsEnabled = scope.HasIndex, Margin = new Avalonia.Thickness(0, 3) };
            ToolTip.SetTip(checkbox, scope.Info);
            checkbox.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(NameSearchScope.Selected)));
            var label = new TextBlock { Text = scope.Label, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            checkbox.Content = label;
            return checkbox;
        });

        _results.SelectionMode = SelectionMode.Single;
        _results.ItemTemplate = new FuncDataTemplate<NameSearchHit>((hit, _) =>
        {
            if (hit is null) return new TextBlock();
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,2*,110"), Margin = new Avalonia.Thickness(4, 3) };
            var name = new TextBlock { Text = hit.Name, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            var folder = new TextBlock { Text = hit.Folder, Margin = new Avalonia.Thickness(12, 0), Opacity = 0.75, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            var baseName = new TextBlock { Text = hit.BaseName, Opacity = 0.75, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            Grid.SetColumn(folder, 1);
            Grid.SetColumn(baseName, 2);
            row.Children.Add(name);
            row.Children.Add(folder);
            row.Children.Add(baseName);
            return row;
        });

        var all = new Button { Content = "Todas", Margin = new Avalonia.Thickness(0, 0, 6, 0) };
        var none = new Button { Content = "Ninguna" };
        var reveal = new Button { Content = "Mostrar en Finder", Margin = new Avalonia.Thickness(0, 0, 6, 0) };
        var open = new Button { Content = "Abrir", MinWidth = 80 };
        var close = new Button { Content = "Cerrar", MinWidth = 80, Margin = new Avalonia.Thickness(6, 0, 0, 0) };
        all.Click += (_, _) => { foreach (var scope in _scopes.Where(scope => scope.HasIndex)) scope.Selected = true; };
        none.Click += (_, _) => { foreach (var scope in _scopes) scope.Selected = false; };
        reveal.Click += (_, _) => RevealSelected();
        open.Click += (_, _) => OpenSelected();
        close.Click += (_, _) => Close();
        _query.TextChanged += (_, _) => RestartSearch();
        _query.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _results.Items.Count > 0)
            {
                _results.Focus();
                if (_results.SelectedIndex < 0) _results.SelectedIndex = 0;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
        };
        _results.DoubleTapped += (_, _) => OpenSelected();
        _results.KeyDown += (_, e) => { if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; } };
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await SearchAsync(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Opened += (_, _) =>
        {
            _query.Focus();
            // Read ahead while the user types: the first time a large index takes seconds
            foreach (var scope in _scopes.Where(scope => scope.HasIndex && !scope.IsInbox))
                _ = IndexPathCache.Load(scope.IndexDirectory, Stamp(scope.IndexDirectory));
        };
        Closed += (_, _) =>
        {
            _debounce.Stop();
            _searchCts?.Cancel();
            ChosenPath = (_results.SelectedItem as NameSearchHit)?.FullPath;
        };

        MacIcons.WithIcon(reveal, "FolderOpenOutline");
        MacIcons.Describe(reveal, "Mostrar en Finder el fichero seleccionado, en su carpeta");
        MacIcons.WithIcon(open, "OpenInNew");
        open.Classes.Add("accent");
        var scopeButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        scopeButtons.Children.Add(all);
        scopeButtons.Children.Add(none);
        var left = new DockPanel();
        var scopeTitle = new TextBlock { Text = "Dónde buscar", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(scopeTitle, Dock.Top);
        DockPanel.SetDock(scopeButtons, Dock.Bottom);
        left.Children.Add(scopeTitle);
        left.Children.Add(scopeButtons);
        left.Children.Add(_scopeList); // the last child takes the room that is left

        var footer = new DockPanel { Margin = new Avalonia.Thickness(0, 10, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(reveal);
        buttons.Children.Add(open);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(_status);
        _status.VerticalAlignment = VerticalAlignment.Center;

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("230,12,*"), RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Avalonia.Thickness(14) };
        _query.Margin = new Avalonia.Thickness(0, 0, 0, 10);
        Grid.SetColumnSpan(_query, 3);
        body.Children.Add(_query);
        Grid.SetRow(left, 1);
        body.Children.Add(left);
        Grid.SetColumn(_results, 2);
        Grid.SetRow(_results, 1);
        body.Children.Add(_results);
        Grid.SetRow(footer, 2);
        Grid.SetColumnSpan(footer, 3);
        body.Children.Add(footer);
        Content = body;
    }

    private void RestartSearch()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task SearchAsync()
    {
        var cts = new CancellationTokenSource();
        var previous = _searchCts;
        _searchCts = cts;
        previous?.Cancel();
        var tokens = TermMatcher.Normalize(_query.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var selected = _scopes.Where(scope => scope.Selected && scope.HasIndex).ToArray();
        if (tokens.Length == 0)
        {
            _results.ItemsSource = null;
            _status.Text = "Escribe parte del nombre.";
            FinishSearchWithoutWork(cts);
            return;
        }
        if (selected.Length == 0)
        {
            _results.ItemsSource = null;
            _status.Text = "Marca al menos una base con índice.";
            FinishSearchWithoutWork(cts);
            return;
        }

        _status.Text = "Buscando…";
        try
        {
            var started = Stopwatch.StartNew();
            var (hits, total) = await Task.Run(() => Find(selected, tokens, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            _results.ItemsSource = hits;
            if (hits.Count > 0) _results.SelectedIndex = 0;
            _status.Text = total == 0 ? "Sin resultados." :
                (total > hits.Count ? $"{hits.Count} de {total} (afina la búsqueda)" : $"{total} resultado(s)") + $" · {started.ElapsedMilliseconds} ms";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status.Text = "Falló la búsqueda por nombre: " + ex.Message; }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) _searchCts = null;
            cts.Dispose();
        }
    }

    private static (List<NameSearchHit> Hits, int Total) Find(NameSearchScope[] scopes, string[] tokens, CancellationToken cancellationToken)
    {
        var byName = new List<(NameSearchHit Hit, string FoldedName)>();
        var byPath = new List<NameSearchHit>();
        var total = 0;
        foreach (var scope in scopes)
        {
            var (paths, folded) = scope.IsInbox
                ? ReadInboxPaths(scope.Definition.BaseRoot, cancellationToken)
                : GetPaths(scope.IndexDirectory, cancellationToken);
            for (var i = 0; i < paths.Length; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (!tokens.All(token => folded[i].Contains(token, StringComparison.Ordinal))) continue;
                total++;
                if (byName.Count + byPath.Count >= MaxResults * 2) continue;
                var name = Path.GetFileName(paths[i]);
                var relativeFolder = Path.GetDirectoryName(paths[i].Replace('/', Path.DirectorySeparatorChar)) ?? "";
                var hit = new NameSearchHit(name, relativeFolder, scope.Definition.Name,
                    Path.Combine(scope.Definition.BaseRoot, paths[i].Replace('/', Path.DirectorySeparatorChar)));
                var foldedName = TermMatcher.Normalize(name);
                if (tokens.All(token => foldedName.Contains(token, StringComparison.Ordinal))) byName.Add((hit, foldedName));
                else byPath.Add(hit);
            }
        }
        var ordered = byName.OrderBy(item => item.Hit.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Hit.Folder, StringComparer.CurrentCultureIgnoreCase).Select(item => item.Hit)
            .Concat(byPath.OrderBy(hit => hit.Folder, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(hit => hit.Name, StringComparer.CurrentCultureIgnoreCase)).Take(MaxResults).ToList();
        return (ordered, total);
    }

    private static DateTimeOffset Stamp(string indexDirectory) => IndexMetadata.TryLoad(indexDirectory)?.LastUpdatedUtc ?? DateTimeOffset.MinValue;

    private static (string[] Paths, string[] Folded) GetPaths(string indexDirectory, CancellationToken cancellationToken)
    {
        var entry = IndexPathCache.Get(indexDirectory, Stamp(indexDirectory), cancellationToken);
        return (entry.Paths, entry.Folded);
    }

    private static (string[] Paths, string[] Folded) ReadInboxPaths(string root, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root)) return (Array.Empty<string>(), Array.Empty<string>());
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                return (Array.Empty<string>(), Array.Empty<string>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return (Array.Empty<string>(), Array.Empty<string>()); }

        var paths = new List<string>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        var checkedEntries = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    if ((checkedEntries++ & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(entry); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
                    if ((attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                    else paths.Add(Path.GetRelativePath(root, entry).Replace('\\', '/'));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        var result = paths.ToArray();
        return (result, result.Select(TermMatcher.Normalize).ToArray());
    }

    private static bool HasUsableIndex(string indexDirectory)
    {
        try { return IndexMetadata.TryLoad(indexDirectory) is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private void FinishSearchWithoutWork(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_searchCts, cts)) _searchCts = null;
        cts.Dispose();
    }

    private void RevealSelected()
    {
        if (_results.SelectedItem is not NameSearchHit hit) { _status.Text = "Selecciona un fichero de la lista."; return; }
        if (!File.Exists(hit.FullPath)) { _status.Text = "El fichero ya no existe; actualiza el índice de su base."; return; }
        try { System.Diagnostics.Process.Start(MacFinderService.CreateRevealStartInfo(hit.FullPath)); }
        catch (Exception ex) { _status.Text = "No se pudo mostrar el fichero en Finder: " + ex.Message; }
    }

    private void OpenSelected()
    {
        if (_results.SelectedItem is not NameSearchHit hit) return;
        if (!File.Exists(hit.FullPath)) { _status.Text = "El fichero ya no existe; actualiza el índice de su base."; return; }
        try { _openFile(hit.FullPath); Close(); }
        catch (Exception ex) { _status.Text = "No se pudo abrir el fichero: " + ex.Message; }
    }
}
