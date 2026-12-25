using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Scrinium.Core;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

/// <summary>A PDF in the list, and the pages read again when it was checked.</summary>
internal sealed class PdfTextItem(PdfTextSuspect source) : INotifyPropertyChanged
{
    private List<PdfPageTexts>? _pages;
    private string? _problem;

    public PdfTextSuspect Source { get; } = source;
    public string Name => Path.GetFileName(Source.RelativePath);
    public string Title => Name + (Source.Accepted ? " ✓" : "");
    public string VerdictText => _problem is not null ? "No se pudo leer" : _pages is null ? "" : PdfTextComparison.Describe(PdfTextComparison.Of(_pages));
    public string KindText => Source.Kind switch
    {
        PdfTextKind.NoText => "Sin texto", PdfTextKind.Doubtful => "Dudoso", PdfTextKind.Repeated => "Letras repetidas", _ => "Solo Scrinium",
    };
    public string Detail => string.Join(" · ", new[]
    {
        KindText, Source.Score.Words == 0 ? "" : (Source.Score.WellFormed * 100).ToString("0") + " % bien", Source.IndexName,
        Path.GetDirectoryName(Source.RelativePath) ?? "", IndexStorage.FormatSize(Source.Size),
    }.Where(part => part.Length > 0));

    public List<PdfPageTexts>? Pages { get => _pages; set { _pages = value; _problem = null; Changed(nameof(VerdictText)); } }
    public string? Problem { get => _problem; set { _problem = value; Changed(nameof(VerdictText)); } }
    public void AcceptedChanged() => Changed(nameof(Title));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public override string ToString() => Name;
}

/// <summary>What the window needs from the application.</summary>
internal sealed class PdfTextsHost
{
    public required string DataDirectory { get; init; }
    public required IReadOnlyList<DuplicateScope> Scopes { get; init; }
    public required MacVisionOcrProvider Ocr { get; init; }

    /// <summary>A PDF was replaced or recovered.</summary>
    public required Func<string, Task> Changed { get; init; }

    /// <summary>Whether a PDF is being annotated: saving it there would undo the replacement.</summary>
    public required Func<string, bool> IsOpen { get; init; }

    /// <summary>Reads some files of a base again into its index; null when the indexes are busy.</summary>
    public required Func<string, IReadOnlyList<string>, IProgress<IndexProgress>, CancellationToken, Task<IndexUpdateResult?>> Reread { get; init; }
}

/// <summary>
/// «Texto de los PDF» (port of PdfTextsWindow of Windows): lists the PDFs of the indexes with no text or a badly recognised one, reads some of their pages again
/// and shows both texts beside the page. Those where ours is better can be replaced, keeping the original (see PdfTextsWindow.Originals.cs).
/// </summary>
internal sealed partial class PdfTextsWindow : Window
{
    private const int PagesToCheck = 5;

    private static readonly (string Label, PdfTextKind[] Kinds, string Help)[] Kinds =
    {
        ("Sin texto y texto dudoso", new[] { PdfTextKind.NoText, PdfTextKind.Doubtful }, "Las fórmulas, las tablas y los anuncios también salen como dudosos"),
        ("Solo sin texto", new[] { PdfTextKind.NoText }, ""),
        ("Solo texto dudoso", new[] { PdfTextKind.Doubtful }, "Las fórmulas, las tablas y los anuncios también salen como dudosos"),
        ("Solo los lee Scrinium (el PDF no tiene texto)", new[] { PdfTextKind.OnlyInIndex }, "Los encuentras en Scrinium, pero no con otros programas"),
        ("Letras repetidas", new[] { PdfTextKind.Repeated }, "Scrinium los leyó mal: pulsa «Leer de nuevo»"),
        ("Reemplazados (originales guardados)", Array.Empty<PdfTextKind>(), ""),
    };

    private readonly PdfTextsHost _host;
    private readonly string _cacheFile;
    private readonly ListBox _scopes = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ComboBox _kind = new() { Width = 330 };
    private readonly CheckBox _showAccepted = new() { Content = "Enseñar también los aceptados" };
    private readonly TextBlock _kindHelp = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _search = new() { Content = "Buscar" };
    private readonly Button _check = new() { Content = "Comprobar" };
    private readonly Button _replace = new() { Content = "Reemplazar…" };
    private readonly Button _reread = new() { Content = "Leer de nuevo" };
    private readonly Button _accept = new() { Content = "Aceptar" };
    private readonly Button _open = new() { Content = "Abrir" };
    private readonly Button _reveal = new() { Content = "Mostrar en Finder" };
    private readonly ProgressBar _progress = new() { IsVisible = false, Minimum = 0, Height = 6 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 4 };
    private readonly TextBlock _noComparison = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly DockPanel _comparison = new() { IsVisible = false };
    private readonly Button _previousPage = MacIcons.Create("ChevronLeft", "Página comprobada anterior");
    private readonly Button _nextPage = MacIcons.Create("ChevronRight", "Página comprobada siguiente");
    private readonly TextBlock _pageText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Image _picture = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _currentTitle = ColumnTitle();
    private readonly TextBlock _oursTitle = ColumnTitle();
    private readonly TextBox _currentText = ReadOnlyText();
    private readonly TextBox _oursText = ReadOnlyText();
    private readonly WrapPanel _pdfBar;
    private readonly WrapPanel _originalsBar;

    private List<PdfTextItem> _items = new();
    private CancellationTokenSource? _running;
    private Button? _runningButton;
    private bool _closed;
    private PdfTextItem? _shown;
    private int _page;

    public PdfTextsWindow(PdfTextsHost host)
    {
        _host = host;
        _cacheFile = Path.Combine(host.DataDirectory, "pdftext-cache.bin");
        _originals = new OriginalsStore(OriginalsFolder(host.DataDirectory));
        Title = "Texto de los PDF — Scrinium";
        Width = 1250;
        Height = 840;
        MinWidth = 860;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _scopes.ItemsSource = host.Scopes;
        _scopes.ItemTemplate = new FuncDataTemplate<DuplicateScope>((scope, _) => new StackPanel
        {
            Spacing = 2,
            Margin = new Avalonia.Thickness(6),
            Children =
            {
                new TextBlock { Text = scope?.Name ?? "", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = scope?.Root ?? "", FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
            },
        });
        foreach (var scope in host.Scopes) _scopes.SelectedItems!.Add(scope);
        _list.ItemTemplate = new FuncDataTemplate<PdfTextItem>((_, _) => Row(nameof(PdfTextItem.Title), nameof(PdfTextItem.Detail), nameof(PdfTextItem.VerdictText)), supportsRecycling: true);
        _originalsList.ItemTemplate = new FuncDataTemplate<OriginalItem>((_, _) => Row(nameof(OriginalItem.Name), nameof(OriginalItem.Detail), nameof(OriginalItem.DateText)), supportsRecycling: true);
        _kind.ItemsSource = Kinds.Select(kind => kind.Label).ToArray();
        _kind.SelectedIndex = 0;

        foreach (var (button, icon, tip) in new[]
                 {
                     (_search, "TextSearch", "Buscar los PDF en los índices elegidos"),
                     (_check, "FileCompare", "Volver a leer cinco páginas de los PDF seleccionados y comparar los dos textos; no los cambia"),
                     (_replace, "FileEditOutline", "Cambiar los PDF comprobados en los que «el nuestro es mejor» por una copia igual con nuestro texto; el original se guarda"),
                     (_reread, "Refresh", "Volver a leer estos PDF y guardar su texto en el índice; los PDF no se cambian"),
                     (_accept, "Check", "Estos PDF están bien así: no volver a enseñarlos mientras no cambien"),
                     (_open, "OpenInNew", "Abrir el PDF seleccionado (también doble clic)"),
                     (_reveal, "FolderOpenOutline", "Mostrar el PDF seleccionado en Finder"),
                     (_openOriginal, "FileSearchOutline", "Abrir el PDF como era antes"),
                     (_openCurrent, "OpenInNew", "Abrir el PDF que hay ahora en su carpeta"),
                     (_recover, "Restore", "Volver a poner el original en su sitio; el que hay ahora va a la Papelera"),
                     (_deleteOriginal, "DeleteOutline", "Borrar para siempre los originales seleccionados; los PDF de tus carpetas no se tocan"),
                 })
        {
            ToolTip.SetTip(button, tip);
            MacIcons.WithIcon(button, icon, label => label == "Parar" ? "StopCircleOutline" : icon);
        }

        _search.Click += async (_, _) => { if (!Stop(_search)) await SearchAsync(); };
        _check.Click += async (_, _) => { if (!Stop(_check)) await CheckAsync(); };
        _reread.Click += async (_, _) => { if (!Stop(_reread)) await RereadAsync(); };
        _accept.Click += (_, _) => ToggleAccepted();
        _open.Click += (_, _) => OpenFile(Selected?.Source.FullPath);
        _list.DoubleTapped += (_, _) => OpenFile(Selected?.Source.FullPath);
        _reveal.Click += (_, _) =>
        {
            if (Selected is not { } item || !File.Exists(item.Source.FullPath)) return;
            try { Process.Start(MacFinderService.CreateRevealStartInfo(item.Source.FullPath)); } catch (Exception ex) { _status.Text = "No se pudo mostrar en Finder: " + ex.Message; }
        };
        _list.SelectionChanged += (_, _) => { if (Selected != _shown) ShowPages(Selected, 0); UpdateButtons(); };
        _kind.SelectionChanged += (_, _) => Rebuild();
        _showAccepted.IsCheckedChanged += (_, _) => Rebuild();
        _previousPage.Click += (_, _) => ShowPages(_shown, _page - 1);
        _nextPage.Click += (_, _) => ShowPages(_shown, _page + 1);
        Closed += (_, _) => { _closed = true; _running?.Cancel(); };
        InitOriginals();

        _pdfBar = MacIcons.Row(_check, _replace, _reread, _accept, MacIcons.Separator(), _open, _reveal);
        _originalsBar = MacIcons.Row(_openOriginal, _openCurrent, MacIcons.Separator(), _recover, _deleteOriginal);
        Content = Layout();
        _status.Text = "Elige dónde buscar y pulsa «Buscar». La primera vez tarda un poco; después solo se miran los PDF nuevos o cambiados.";
        ShowPages(null, 0);
        Rebuild();
    }

    private static TextBlock ColumnTitle() => new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Avalonia.Thickness(0, 0, 0, 4) };
    private static TextBox ReadOnlyText() => new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Top };

    private static Control Row(string title, string detail, string right)
    {
        static TextBlock Bound(string property)
        {
            var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            text.Bind(TextBlock.TextProperty, new Binding(property));
            return text;
        }
        var first = Bound(title);
        first.FontWeight = FontWeight.SemiBold;
        var second = Bound(detail);
        second.FontSize = 11;
        second.Opacity = 0.7;
        var verdict = Bound(right);
        verdict.VerticalAlignment = VerticalAlignment.Center;
        verdict.Margin = new Avalonia.Thickness(10, 0, 0, 0);
        var row = new DockPanel { Margin = new Avalonia.Thickness(6, 3) };
        DockPanel.SetDock(verdict, Dock.Right);
        row.Children.Add(verdict);
        row.Children.Add(new StackPanel { Spacing = 1, Children = { first, second } });
        return row;
    }

    private static T At<T>(T control, int row, int column = 0) where T : Control
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        return control;
    }

    private static DockPanel Titled(Control title, Control content)
    {
        DockPanel.SetDock(title, Dock.Top);
        return new DockPanel { Children = { title, content } };
    }

    private Control Layout()
    {
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*, 6, *, 6, *") };
        var pageTitle = ColumnTitle();
        pageTitle.Text = "La página";
        columns.Children.Add(Titled(pageTitle, new ScrollViewer { Content = _picture }));
        columns.Children.Add(At(new GridSplitter { ResizeDirection = GridResizeDirection.Columns }, 0, 1));
        columns.Children.Add(At(Titled(_currentTitle, _currentText), 0, 2));
        columns.Children.Add(At(new GridSplitter { ResizeDirection = GridResizeDirection.Columns }, 0, 3));
        columns.Children.Add(At(Titled(_oursTitle, _oursText), 0, 4));
        var pager = new DockPanel { Margin = new Avalonia.Thickness(0, 0, 0, 6), Children = { _previousPage, _nextPage, _pageText } };
        DockPanel.SetDock(pager, Dock.Top);
        _comparison.Children.Add(pager);
        _comparison.Children.Add(columns);

        _pdfBar.Margin = _originalsBar.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto, *, Auto, 6, 1.3*") };
        right.RowDefinitions[1].MinHeight = right.RowDefinitions[4].MinHeight = 120;
        var filter = MacIcons.Row(_kind, _showAccepted, _kindHelp);
        filter.Margin = new Avalonia.Thickness(0, 0, 0, 6);
        right.Children.Add(filter);
        right.Children.Add(At(_list, 1));
        right.Children.Add(At(_originalsList, 1));
        right.Children.Add(At(_pdfBar, 2));
        right.Children.Add(At(_originalsBar, 2));
        right.Children.Add(At(new GridSplitter { ResizeDirection = GridResizeDirection.Rows }, 3));
        right.Children.Add(At(new Border { BorderThickness = new Avalonia.Thickness(1), BorderBrush = MacIcons.DividerBrush, Padding = new Avalonia.Thickness(8), Child = new Panel { Children = { _noComparison, _comparison } } }, 4));

        var leftTitle = new TextBlock { Text = "Índices (⌘-clic para varios)", Margin = new Avalonia.Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(leftTitle, Dock.Top);
        _search.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        DockPanel.SetDock(_search, Dock.Bottom);
        var left = new DockPanel { Children = { leftTitle, _search, _scopes } };

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("240, 12, *"), Children = { left, At(right, 0, 2) } };
        var intro = new TextBlock
        {
            Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 0, 0, 10),
            Text = "Busca los PDF que no tienen texto o lo tienen mal reconocido, con el texto que ya guardan los índices (no abre ni descarga los ficheros). «Comprobar» vuelve a leer cinco páginas y pone los dos textos lado a lado. «Reemplazar» pone nuestro texto en el PDF y guarda el original.",
        };
        DockPanel.SetDock(intro, Dock.Top);
        _status.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        DockPanel.SetDock(_status, Dock.Bottom);
        DockPanel.SetDock(_progress, Dock.Bottom);
        return new DockPanel { Margin = new Avalonia.Thickness(14), Children = { intro, _status, _progress, body } };
    }

    private PdfTextItem? Selected => _list.SelectedItem as PdfTextItem;
    private List<PdfTextItem> Chosen => _list.SelectedItems?.OfType<PdfTextItem>().ToList() ?? new List<PdfTextItem>();

    private static string Count(int n, string one, string many) => n.ToString("N0") + " " + (n == 1 ? one : many);

    // ---- What is running: its button becomes «Parar» ----

    private bool Stop(Button button)
    {
        if (_running is null) return false;
        if (_runningButton == button) _running.Cancel();
        return true;
    }

    private CancellationTokenSource Start(Button button, int total)
    {
        _running = new CancellationTokenSource();
        _runningButton = button;
        button.Tag = button == _search ? "Buscar" : button == _check ? "Comprobar" : button == _reread ? "Leer de nuevo" : button == _replace ? "Reemplazar…" : "Recuperar el anterior";
        button.Content = "Parar";
        _progress.Maximum = Math.Max(1, total);
        _progress.Value = 0;
        _progress.IsVisible = true;
        _scopes.IsEnabled = _kind.IsEnabled = false;
        UpdateButtons();
        return _running;
    }

    private void Finish()
    {
        if (_runningButton is { } button) button.Content = (string)button.Tag!;
        _running = null;
        _runningButton = null;
        _progress.IsVisible = false;
        _scopes.IsEnabled = _kind.IsEnabled = true;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var chosen = Chosen;
        bool Can(Button button, bool when) => _running is null ? when : _runningButton == button;
        _search.IsEnabled = Can(_search, true);
        _check.IsEnabled = Can(_check, chosen.Any(item => item.Source.Kind != PdfTextKind.Repeated));
        _reread.IsEnabled = Can(_reread, chosen.Any(item => item.Source.Kind == PdfTextKind.Repeated));
        _replace.IsEnabled = Can(_replace, chosen.Any(CanReplace));
        _accept.IsEnabled = _running is null && chosen.Count > 0;
        _accept.Content = chosen.Count > 0 && chosen.All(item => item.Source.Accepted) ? "Quitar el aceptado" : "Aceptar";
        _open.IsEnabled = _reveal.IsEnabled = chosen.Count == 1;
        var kept = ChosenOriginals;
        _openOriginal.IsEnabled = kept.Count == 1;
        _openCurrent.IsEnabled = kept.Count == 1 && kept[0].Source.Path.Length > 0;
        _recover.IsEnabled = _running is null && kept.Any(item => item.Source.Path.Length > 0);
        _deleteOriginal.IsEnabled = _running is null && kept.Count > 0;
    }

    private void OpenFile(string? path)
    {
        if (path is null) return;
        if (!File.Exists(path)) { _status.Text = "Ya no está en su sitio: " + path; return; }
        try { Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { path }, UseShellExecute = false }); }
        catch (Exception ex) { _status.Text = "No se pudo abrir: " + ex.Message; }
    }

    // ---- The list ----

    private async Task SearchAsync()
    {
        var sources = (_scopes.SelectedItems?.OfType<DuplicateScope>() ?? Array.Empty<DuplicateScope>())
            .Select(scope => new NearDuplicateSource { Name = scope.Name, BaseRoot = scope.Root, IndexDirectory = scope.IndexDirectory }).ToList();
        if (sources.Count == 0) { _status.Text = "Elige al menos un índice."; return; }

        var source = Start(_search, 1);
        var started = Stopwatch.StartNew();
        _status.Text = "Mirando el texto de los PDF…";
        try
        {
            var result = await Task.Run(() => PdfTextReview.Find(sources, _cacheFile, _host.Ocr.IsIndexedText, (done, total) => Dispatcher.UIThread.Post(() =>
            {
                if (_running != source) return; // a late report must not overwrite the summary
                _progress.Maximum = Math.Max(1, total);
                _progress.Value = done;
                _status.Text = $"Mirando el texto de los PDF: {done:N0} de {total:N0} documentos";
            }), source.Token));

            var known = _items.Where(item => item.Pages is not null).GroupBy(item => item.Source.FullPath, PathSemantics.Comparer).ToDictionary(group => group.Key, group => group.First(), PathSemantics.Comparer);
            _items = result.Suspects.Select(suspect => new PdfTextItem(suspect)
            {
                Pages = known.TryGetValue(suspect.FullPath, out var old) && old.Source.Size == suspect.Size && old.Source.ModifiedTicks == suspect.ModifiedTicks ? old.Pages : null,
            }).ToList();
            Rebuild();
            string Of(PdfTextKind kind) => result.Suspects.Count(suspect => suspect.Kind == kind && !suspect.Accepted).ToString("N0");
            _status.Text = $"{result.Pdfs:N0} PDF: {Of(PdfTextKind.NoText)} sin texto, {Of(PdfTextKind.Doubtful)} con texto dudoso, {Of(PdfTextKind.OnlyInIndex)} que solo lee Scrinium, {Of(PdfTextKind.Repeated)} con letras repetidas"
                + (result.Pending > 0 ? $"; {result.Pending:N0} aún sin indexar" : "") + $" ({started.Elapsed.TotalSeconds:0} s)";
            MacAppLog.Info("Texto de los PDF: " + _status.Text);
        }
        catch (OperationCanceledException) { _status.Text = "Búsqueda detenida. Lo mirado queda guardado: vuelve a buscar para continuar donde se quedó."; }
        catch (Exception ex) { MacAppLog.Error("Texto de los PDF: " + ex); _status.Text = "Error al buscar: " + ex.Message; }
        finally { Finish(); }
    }

    private void Rebuild()
    {
        var originals = ShowingOriginals;
        _list.IsVisible = _pdfBar.IsVisible = _showAccepted.IsVisible = !originals;
        _originalsList.IsVisible = _originalsBar.IsVisible = originals;
        if (originals) { ShowOriginals(); ShowPages(null, 0); UpdateButtons(); return; }
        var (_, kinds, help) = Kinds[Math.Max(0, _kind.SelectedIndex)];
        _kindHelp.Text = help;
        var selected = Selected;
        var shown = _items.Where(item => kinds.Contains(item.Source.Kind) && (_showAccepted.IsChecked == true || !item.Source.Accepted)).ToList();
        _list.ItemsSource = shown;
        if (selected is not null && shown.Contains(selected)) _list.SelectedItem = selected;
        else ShowPages(null, 0);
        UpdateButtons();
    }

    private void ToggleAccepted()
    {
        var chosen = Chosen;
        var accept = !chosen.All(item => item.Source.Accepted);
        try
        {
            foreach (var group in chosen.GroupBy(item => item.Source.BaseRoot, PathSemantics.Comparer))
            {
                var accepted = PdfTextAccepted.Load(group.Key);
                foreach (var item in group) accepted.Set(item.Source, accept);
                accepted.Save();
                foreach (var item in group) { item.Source.Accepted = accept; item.AcceptedChanged(); }
            }
            _status.Text = accept ? Count(chosen.Count, "PDF aceptado: no volverá a salir mientras no cambie.", "PDF aceptados: no volverán a salir mientras no cambien.")
                : Count(chosen.Count, "PDF vuelve a la lista.", "PDF vuelven a la lista.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MacAppLog.Error("Texto de los PDF: aceptar: " + ex); _status.Text = "No se pudo guardar: " + ex.Message; }
        Rebuild();
    }

    /// <summary>Reads again the PDFs whose letters were stored several times; then the list is made anew.</summary>
    private async Task RereadAsync()
    {
        var chosen = Chosen.Where(item => item.Source.Kind == PdfTextKind.Repeated).ToList();
        if (chosen.Count == 0) return;
        var source = Start(_reread, chosen.Count);
        var progress = new Progress<IndexProgress>(step =>
        {
            if (_running != source) return;
            _progress.Value = Math.Max(_progress.Value, step.Processed);
            _status.Text = $"Leyendo de nuevo: {_progress.Value:0} de {chosen.Count}";
        });
        int read = 0, failed = 0;
        var problem = "";
        try
        {
            // One file can be in two bases, and each index has its own copy of the text
            foreach (var group in chosen.GroupBy(item => item.Source.BaseRoot, PathSemantics.Comparer))
            {
                if (await _host.Reread(group.Key, group.Select(item => item.Source.RelativePath).ToList(), progress, source.Token) is not { } result)
                {
                    problem = "Hay una actualización de índices en curso: espera a que termine. ";
                    break;
                }
                read += result.Updated;
                failed += result.Failures.Count;
            }
        }
        catch (OperationCanceledException) { problem = "Lectura detenida; lo leído queda guardado. "; }
        catch (Exception ex) { MacAppLog.Error("Texto de los PDF: leer de nuevo: " + ex); problem = "Error: " + ex.Message + " "; }
        finally { Finish(); }
        if (_closed) return;
        if (read + failed > 0) await SearchAsync();
        _status.Text = problem + Count(read, "PDF leído de nuevo", "PDF leídos de nuevo") + (failed > 0 ? $"; {failed} no se pudieron leer (mira el registro)" : "") + ". " + (read + failed > 0 ? _status.Text : "");
    }

    // ---- The comparison ----

    private async Task CheckAsync()
    {
        var chosen = Chosen.Where(item => item.Source.Kind != PdfTextKind.Repeated).ToList();
        if (chosen.Count == 0) return;
        var source = Start(_check, chosen.Count);
        var progress = new Progress<string>(text => { if (_running == source) _status.Text = text; });
        var done = 0;
        try
        {
            foreach (var item in chosen)
            {
                try
                {
                    if (!File.Exists(item.Source.FullPath)) throw new FileNotFoundException("ya no está en su sitio");
                    item.Pages = await Task.Run(() => _host.Ocr.ComparePagesAsync(item.Source.FullPath, PagesToCheck, progress, source.Token), source.Token);
                    MacAppLog.Info($"Texto de los PDF: {item.Source.FullPath}: {item.VerdictText}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { item.Problem = ex.Message; MacAppLog.Warn($"Texto de los PDF: no se pudo comprobar {item.Source.FullPath}: {ex.Message}"); }
                _progress.Value = ++done;
                if (item == Selected) ShowPages(item, 0);
            }
            _status.Text = chosen.Count == 1 ? $"{chosen[0].Name}: {chosen[0].VerdictText.ToLowerInvariant()}" + (chosen[0].Problem is { } problem ? $" ({problem})" : "")
                : $"{done} PDF comprobados. " + string.Join(" · ", chosen.GroupBy(item => item.VerdictText).OrderByDescending(group => group.Count()).Select(group => $"{group.Key}: {group.Count()}"));
        }
        catch (OperationCanceledException) { _status.Text = $"Comprobación detenida: {done} de {chosen.Count}."; }
        finally { Finish(); }
    }

    private void ShowPages(PdfTextItem? item, int page)
    {
        _shown = item;
        var pages = item?.Problem is null ? item?.Pages : null;
        var any = pages is { Count: > 0 };
        _comparison.IsVisible = any;
        _noComparison.IsVisible = !any;
        _noComparison.Text = item?.Problem is { } problem ? "No se pudo leer este PDF: " + problem
            : item?.Source.Kind == PdfTextKind.Repeated ? "Este PDF dibuja cada letra varias veces y Scrinium las guardó todas («llaa»), así que no se encuentra al buscar.\nEl PDF está bien: no necesita OCR. Pulsa «Leer de nuevo» para guardar bien su texto."
            : ShowingOriginals ? "Abre el original y el actual para compararlos. «Recuperar el anterior» deja el PDF como estaba.\nLos originales no se borran solos: elimínalos cuando estés conforme con los nuevos."
            : "Selecciona un PDF y pulsa «Comprobar» para ver aquí la página, el texto que tiene y el nuestro.";
        var old = _picture.Source as Bitmap;
        _picture.Source = null;
        old?.Dispose();
        if (!any) return;

        _page = Math.Clamp(page, 0, pages!.Count - 1);
        var shown = pages[_page];
        _previousPage.IsEnabled = _page > 0;
        _nextPage.IsEnabled = _page < pages.Count - 1;
        _pageText.Text = $"Página {shown.Page} ({_page + 1} de {pages.Count} comprobadas): "
            + (shown.Verdict is { } verdict ? PdfTextComparison.Describe(verdict).ToLowerInvariant() : "casi sin texto, no cuenta") + $". En conjunto: {item!.VerdictText.ToLowerInvariant()}.";
        _currentTitle.Text = WithScore("El texto del PDF", shown.Current);
        _oursTitle.Text = WithScore("Nuestro OCR", shown.Ours);
        _currentText.Text = shown.Current.Trim().Length == 0 ? "(no tiene)" : shown.Current;
        _oursText.Text = shown.Ours.Trim().Length == 0 ? "(no se lee nada)" : shown.Ours;
        _currentText.CaretIndex = _oursText.CaretIndex = 0;
        if (shown.Picture is { Length: > 0 }) _picture.Source = new Bitmap(new MemoryStream(shown.Picture));
    }

    private static string WithScore(string title, string text)
    {
        var score = TextScore.Of(text);
        return title + (score.Words == 0 ? "" : $" · {Count(score.Words, "palabra", "palabras")}, {score.WellFormed * 100:0} % bien");
    }
}
