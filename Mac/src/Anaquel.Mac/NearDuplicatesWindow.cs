using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Threading;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

/// <summary>A document in a group of near-duplicates.</summary>
internal sealed class NearFile
{
    public required NearDuplicateFile Source { get; init; }
    public required string GroupTitle { get; init; }
    public required int Group { get; init; }
    public string FullPath => Path.Combine(Source.BaseRoot, Source.RelativePath.Replace('/', Path.DirectorySeparatorChar));
    public string Name => Path.GetFileName(Source.RelativePath);
    public string SizeText => Source.Size < 1024 * 1024 ? $"{Source.Size / 1024.0:0.#} KB" : $"{Source.Size / 1024.0 / 1024.0:0.#} MB";
    public string DateText => new DateTime(Source.ModifiedTicks, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    public string SimilarityText => (Source.Similarity * 100).ToString("0", CultureInfo.CurrentCulture) + " %";
}

/// <summary>
/// «Casi iguales» (port of Anaquel 1.19.0): groups the documents of the indexes that have almost the same text (another name, retouched, another format,
/// scanned again) from the text the indexes already store, without opening the files. The first reading is long and can be stopped; what was read is
/// remembered. The surplus goes to the Trash, never a whole group and never a file that changed since it was indexed.
/// </summary>
internal sealed class NearDuplicatesWindow : Window
{
    private static readonly (string Label, double Threshold)[] Levels =
    {
        ("Muy parecidos (85 %)", 0.85), ("Parecidos (65 %)", 0.65), ("Algo parecidos (40 %)", 0.40),
    };

    private readonly string _cacheFile;
    private readonly Func<IReadOnlyList<string>, Task>? _afterTrash;
    private readonly ListBox _scopes = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ComboBox _level = new() { Width = 200 };
    private readonly ComboBox _keep = new() { Width = 200 };
    private readonly Button _search = new() { Content = "Buscar casi iguales" };
    private readonly Button _selectExtras = new() { Content = "Seleccionar sobrantes" };
    private readonly Button _open = new() { Content = "Abrir" };
    private readonly Button _reveal = new() { Content = "Mostrar en Finder" };
    private readonly Button _trash = new() { Content = "Enviar a la Papelera" };
    private readonly ProgressBar _progress = new() { IsVisible = false, Minimum = 0, Height = 6 };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly List<NearFile> _files = new();
    private CancellationTokenSource? _running;

    public NearDuplicatesWindow(string dataDirectory, IReadOnlyList<DuplicateScope> scopes, Func<IReadOnlyList<string>, Task>? afterTrash)
    {
        _cacheFile = Path.Combine(dataDirectory, "neardup-cache.bin");
        _afterTrash = afterTrash;
        Title = "Casi iguales — Scrinium";
        Width = 1080;
        Height = 720;
        MinWidth = 800;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _scopes.ItemsSource = scopes;
        _scopes.ItemTemplate = new FuncDataTemplate<DuplicateScope>((scope, _) => new StackPanel
        {
            Spacing = 2,
            Margin = new Avalonia.Thickness(6),
            Children =
            {
                new TextBlock { Text = scope?.Name ?? "", FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = scope?.Root ?? "", FontSize = 11, Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            },
        });
        foreach (var scope in scopes) _scopes.SelectedItems!.Add(scope);
        _list.ItemTemplate = new FuncDataTemplate<NearFile>((file, _) => new StackPanel
        {
            Spacing = 2,
            Margin = new Avalonia.Thickness(7, 5),
            Children =
            {
                new TextBlock { Text = file?.GroupTitle ?? "", FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = file is null ? "" : $"{file.Name} — {file.FullPath}", FontSize = 11, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = file is null ? "" : $"{file.Source.IndexName} · {file.SizeText} · {file.DateText} · parecido {file.SimilarityText}", FontSize = 11, Opacity = 0.7 },
            },
        });
        _level.ItemsSource = Levels.Select(level => level.Label).ToArray();
        _level.SelectedIndex = 1;
        _keep.ItemsSource = new[] { "Conservar el más grande", "Conservar el más reciente", "Conservar el más antiguo" };
        _keep.SelectedIndex = 0;
        ToolTip.SetTip(_level, "Cuánto tienen que parecerse los textos. 65 % encuentra copias retocadas; 40 %, además, el mismo texto con otro OCR.");

        _search.Click += async (_, _) => { if (_running is not null) _running.Cancel(); else await SearchAsync(); };
        _selectExtras.Click += (_, _) => SelectExtras();
        _open.Click += (_, _) => OpenSelected();
        _list.DoubleTapped += (_, _) => OpenSelected();
        _reveal.Click += (_, _) =>
        {
            if (_list.SelectedItem is NearFile file && File.Exists(file.FullPath))
                try { Process.Start(MacFinderService.CreateRevealStartInfo(file.FullPath)); } catch (Exception ex) { _status.Text = "No se pudo mostrar en Finder: " + ex.Message; }
        };
        _trash.Click += async (_, _) => await TrashSelectedAsync();
        Closed += (_, _) => _running?.Cancel();

        MacIcons.WithIcon(_search, "FileCompare");
        MacIcons.WithIcon(_selectExtras, "CheckAll");
        MacIcons.WithIcon(_trash, "DeleteOutline");
        MacIcons.WithIcon(_open, "OpenInNew");
        MacIcons.WithIcon(_reveal, "FolderOpenOutline");
        var options = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        options.Children.Add(new TextBlock { Text = "Parecido:", VerticalAlignment = VerticalAlignment.Center });
        options.Children.Add(_level);
        options.Children.Add(_search);
        // As in the duplicates window: what to do with the documents, under the list
        var actions = MacIcons.Row(_keep, _selectExtras, _trash, MacIcons.Separator(), _open, _reveal);
        actions.Margin = new Avalonia.Thickness(0, 8, 0, 0);

        var left = new DockPanel { Margin = new Avalonia.Thickness(12, 0, 6, 12) };
        var leftTitle = new TextBlock { Text = "Índices (⌘-clic para varios)", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(leftTitle, Dock.Top);
        left.Children.Add(leftTitle);
        left.Children.Add(_scopes);
        var right = new DockPanel { Margin = new Avalonia.Thickness(6, 0, 12, 12) };
        foreach (var top in new Control[] { new TextBlock { Text = "Documentos casi iguales", FontSize = 16, Margin = new Avalonia.Thickness(0, 0, 0, 8) }, options, _progress })
        {
            DockPanel.SetDock(top, Dock.Top);
            right.Children.Add(top);
        }
        DockPanel.SetDock(actions, Dock.Bottom);
        right.Children.Add(actions);
        right.Children.Add(_list);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("280, *") };
        body.Children.Add(left);
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        var root = new DockPanel { Margin = new Avalonia.Thickness(0, 12, 0, 0) };
        _status.Margin = new Avalonia.Thickness(12, 0, 12, 12);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(body);
        Content = root;
        _status.Text = "Elige dónde buscar y cuánto tienen que parecerse; después pulsa «Buscar casi iguales». Se usa el texto que guardan los índices.";
    }

    private void SetRunning(bool running)
    {
        _search.Content = running ? "Parar" : "Buscar casi iguales";
        _progress.IsVisible = running;
        _scopes.IsEnabled = _level.IsEnabled = _selectExtras.IsEnabled = _trash.IsEnabled = !running;
    }

    private async Task SearchAsync()
    {
        var scopes = _scopes.SelectedItems?.Cast<DuplicateScope>().ToList() ?? new List<DuplicateScope>();
        if (scopes.Count == 0) { _status.Text = "Elige al menos un índice."; return; }
        var threshold = Levels[Math.Max(0, _level.SelectedIndex)].Threshold;
        var sources = scopes.Select(scope => new NearDuplicateSource { Name = scope.Name, BaseRoot = scope.Root, IndexDirectory = scope.IndexDirectory }).ToList();
        var source = _running = new CancellationTokenSource();
        SetRunning(true);
        var started = Stopwatch.StartNew();
        _status.Text = "Leyendo el texto de los documentos…";
        try
        {
            var groups = await Task.Run(() => NearDuplicateFinder.Find(sources, _cacheFile, threshold,
                (done, total) => Dispatcher.UIThread.Post(() =>
                {
                    _progress.Maximum = Math.Max(1, total);
                    _progress.Value = done;
                    _status.Text = $"Leyendo el texto de los documentos: {done} de {total}";
                }), source.Token));
            _files.Clear();
            var number = 0;
            foreach (var group in groups)
            {
                // Only what is still on disk can be compared or removed
                var alive = group.Files.Where(f => File.Exists(Path.Combine(f.BaseRoot, f.RelativePath.Replace('/', Path.DirectorySeparatorChar)))).ToList();
                if (alive.Count < 2) continue;
                number++;
                var title = $"Grupo {number} · {alive.Count} documentos · «{Path.GetFileName(alive[0].RelativePath)}»";
                foreach (var file in alive) _files.Add(new NearFile { Source = file, GroupTitle = title, Group = number });
            }
            Rebuild();
            ShowSummary(started.Elapsed.TotalSeconds);
            MacAppLog.Info($"Casi iguales ({threshold:0.00}): {_status.Text}");
        }
        catch (OperationCanceledException) { _status.Text = "Búsqueda detenida. Lo leído queda guardado: vuelve a buscar para continuar donde se quedó."; }
        catch (Exception ex) { MacAppLog.Warn("Casi iguales: " + ex.Message); _status.Text = "Error al buscar: " + ex.Message; }
        finally
        {
            _running = null;
            SetRunning(false);
        }
    }

    private void ShowSummary(double seconds = 0)
    {
        var groups = _files.Select(f => f.Group).Distinct().Count();
        var time = seconds > 0 ? $" ({seconds:0.0} s)" : "";
        _status.Text = groups == 0
            ? "No hay documentos casi iguales con esta tolerancia." + time
            : $"{groups} grupo(s), {_files.Count} documentos{time}. Ábrelos para compararlos antes de borrar nada.";
    }

    private void Rebuild() => _list.ItemsSource = _files.OrderBy(f => f.Group).ThenByDescending(f => f.Source.Similarity).ThenByDescending(f => f.Source.Size).ToList();

    private void SelectExtras()
    {
        _list.SelectedItems!.Clear();
        foreach (var group in _files.GroupBy(f => f.Group))
        {
            var keep = _keep.SelectedIndex switch
            {
                1 => group.OrderByDescending(f => f.Source.ModifiedTicks).First(),
                2 => group.OrderBy(f => f.Source.ModifiedTicks).First(),
                _ => group.OrderByDescending(f => f.Source.Size).First(),
            };
            foreach (var file in group.Where(f => f != keep)) _list.SelectedItems.Add(file);
        }
        _status.Text = $"{_list.SelectedItems.Count} documento(s) seleccionados; se conserva uno de cada grupo. Compáralos antes de enviarlos a la Papelera: «casi iguales» no es «iguales».";
    }

    private void OpenSelected()
    {
        if (_list.SelectedItem is not NearFile file || !File.Exists(file.FullPath)) return;
        try { Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { file.FullPath }, UseShellExecute = false }); }
        catch (Exception ex) { _status.Text = "No se pudo abrir: " + ex.Message; }
    }

    private async Task TrashSelectedAsync()
    {
        var chosen = _list.SelectedItems?.Cast<NearFile>().ToList() ?? new List<NearFile>();
        if (chosen.Count == 0) { _status.Text = "Selecciona primero los documentos a enviar a la Papelera."; return; }
        if (chosen.GroupBy(f => f.Group).FirstOrDefault(g => g.Count() >= _files.Count(f => f.Group == g.Key)) is { } whole)
        {
            _status.Text = $"Has seleccionado todos los documentos de un grupo («{whole.First().Name}»). Deja al menos uno de cada grupo.";
            return;
        }

        // The text came from the index: a file that changed since it was indexed is not judged here
        var eligible = new List<NearFile>();
        var problems = new List<string>();
        foreach (var file in chosen)
        {
            var info = new FileInfo(file.FullPath);
            if (!info.Exists) continue;
            if (info.Length != file.Source.Size || info.LastWriteTimeUtc.Ticks != file.Source.ModifiedTicks) problems.Add(file.Name + ": ha cambiado desde la última actualización del índice");
            else eligible.Add(file);
        }
        if (eligible.Count == 0) { _status.Text = "No se envió nada a la Papelera. " + string.Join(" · ", problems.Take(2)); return; }

        var roots = eligible.Select(f => f.Source.BaseRoot).Distinct(PathSemantics.Comparer).ToArray();
        IReadOnlyList<string> prepared;
        try { prepared = InboxTrashService.PrepareManagedTrashPaths(eligible.Select(f => f.FullPath), roots); }
        catch (Exception ex) { _status.Text = "No se pudo preparar la selección: " + ex.Message; return; }
        var detail = $"Son casi iguales, no idénticos: asegúrate de que no pierdes nada que solo esté en ellos. Tamaño total: {eligible.Sum(f => f.Source.Size) / 1024.0 / 1024.0:0.#} MB.";
        if (await new TrashConfirmationDialog(prepared.Count, detail).ShowDialog<bool>(this) != true) return;

        _trash.IsEnabled = false;
        var trashed = new List<string>();
        try
        {
            await InboxTrashService.TrashManagedPathsAsync(prepared, roots);
            trashed.AddRange(prepared);
        }
        catch (TrashBatchException ex) { trashed.AddRange(prepared.Take(ex.CompletedCount)); problems.Add(ex.Message); }
        catch (Exception ex) { problems.Add(ex.Message); }
        foreach (var path in trashed) MacAppLog.Info("Casi iguales: a la Papelera " + path);
        _files.RemoveAll(f => trashed.Contains(f.FullPath, PathSemantics.Comparer));
        foreach (var single in _files.GroupBy(f => f.Group).Where(g => g.Count() < 2).SelectMany(g => g).ToList()) _files.Remove(single);
        Rebuild();
        _trash.IsEnabled = true;
        if (trashed.Count > 0 && _afterTrash is not null) await _afterTrash(trashed);
        _status.Text = $"{trashed.Count} documento(s) enviados a la Papelera." + (problems.Count > 0 ? " " + string.Join(" · ", problems.Take(3)) : "");
    }
}
