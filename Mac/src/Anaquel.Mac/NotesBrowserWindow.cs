using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Anaquel.Mac;

/// <summary>
/// «Anotaciones de los PDF» (port of Anaquel 1.12.0–1.21.0): every highlight, underline, strike-out, note, free text and drawing of the PDFs of a folder
/// (or the Inbox, some bases or all of them) in one searchable list. A double click opens the PDF at that page; the visible notes can be saved as a
/// Markdown document. «Solo las nuevas» shows what appeared since the last complete export or «Marcar como vistas».
/// </summary>
internal sealed class NotesBrowserWindow : Window
{
    private static readonly (string Label, string? Kind)[] Kinds =
    {
        ("Todas las clases", null), ("Resaltados", "Resaltado"), ("Subrayados", "Subrayado"), ("Tachados", "Tachado"),
        ("Notas", "Nota"), ("Texto libre", "Texto"), ("Dibujos a mano", "Dibujo a mano"),
    };

    public sealed record Callbacks(
        string DataDirectory,
        Func<string?> CurrentFolder,
        Func<string> Inbox,
        Func<IReadOnlyList<(string Name, string Root)>> Bases,
        Func<string, bool> MayRead,
        Func<IReadOnlyList<FileInfo>, CancellationToken, IReadOnlySet<string>>? Placeholders,
        Action<string, int> Open,
        Action<string> Exported,
        Func<List<string>> ChosenBases,
        Action<List<string>> SetChosenBases,
        Func<long> SeenUntil,
        Action<long> SetSeenUntil,
        Func<IEnumerable<string>, IReadOnlyDictionary<string, string>>? DocumentIds = null);

    private readonly Callbacks _callbacks;
    private readonly List<CatalogNote> _notes = new();
    private readonly ComboBox _scope = new() { Width = 270 };
    private readonly ComboBox _kind = new() { Width = 150 };
    private readonly TextBox _filter = new() { Width = 200, PlaceholderText = "Buscar en las anotaciones" };
    private readonly CheckBox _newOnly = new() { Content = "Solo las nuevas", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _cancel = new() { Content = "Parar", IsVisible = false };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly ListBox _list = new();
    private readonly DispatcherTimer _refreshSoon = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private CancellationTokenSource? _scan;
    private int _pdfsDone, _pdfsTotal, _newCount, _scopeBefore;
    private long _seenUntil;
    private bool _settingScope; // the scope is being changed from code: its handler must not react (it would ask again, or restart the scan)

    public NotesBrowserWindow(Callbacks callbacks)
    {
        _callbacks = callbacks;
        _seenUntil = callbacks.SeenUntil();
        Title = "Anotaciones de los PDF";
        Width = 1100;
        Height = 720;
        MinWidth = 760;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _scope.ItemsSource = new[]
        {
            "La carpeta abierta y sus subcarpetas", "El Inbox", "Las bases elegidas…", "Todas las bases y el Inbox (la primera vez puede tardar mucho)",
        };
        _kind.ItemsSource = Kinds.Select(k => k.Label).ToArray();
        _kind.SelectedIndex = 0;
        var folder = callbacks.CurrentFolder();
        SetScope(folder is not null && Directory.Exists(folder) ? 0 : 1);
        ToolTip.SetTip(_scope, "Qué PDF se leen. La primera vez tarda (hay que abrir cada PDF); después solo se leen los nuevos o cambiados.");

        var bases = new Button { Content = "Bases…" };
        var seen = new Button { Content = "Marcar como vistas" };
        var refresh = new Button { Content = "Volver a leer" };
        var export = new Button { Content = "Guardar en el Inbox" };
        ToolTip.SetTip(bases, "Elegir qué bases leer");
        ToolTip.SetTip(seen, "Marcar todas las anotaciones como vistas: dejan de contar como nuevas");
        ToolTip.SetTip(export, "Guardar en el Inbox, como un documento Markdown, las anotaciones que se ven");
        ToolTip.SetTip(_list, "Doble clic o Intro: abre el PDF en esa página");

        _scope.SelectionChanged += async (_, _) =>
        {
            if (_settingScope) return;
            // «Las bases elegidas…» asks which ones first; cancelling keeps the previous scope
            if (_scope.SelectedIndex == 2 && !await ChooseBasesAsync()) { SetScope(_scopeBefore); return; }
            _scopeBefore = _scope.SelectedIndex;
            StartScan();
        };
        bases.Click += async (_, _) =>
        {
            if (!await ChooseBasesAsync()) return;
            SetScope(2);
            StartScan();
        };
        _kind.SelectionChanged += (_, _) => RefreshView();
        _filter.TextChanged += (_, _) => RefreshView();
        _newOnly.IsCheckedChanged += (_, _) => RefreshView();
        seen.Click += (_, _) => MarkAllSeen();
        refresh.Click += (_, _) => StartScan();
        export.Click += (_, _) => Export();
        _cancel.Click += (_, _) => _scan?.Cancel();
        _refreshSoon.Tick += (_, _) => { _refreshSoon.Stop(); RefreshView(); };
        _list.DoubleTapped += (_, _) => OpenSelected();
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; OpenSelected(); } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        _list.ItemTemplate = new FuncDataTemplate<CatalogNote>((note, _) =>
        {
            var panel = new StackPanel { Spacing = 2, Margin = new Avalonia.Thickness(2, 4) };
            panel.Children.Add(new TextBlock
            {
                Text = note is null ? "" : $"{note.Document} · p. {note.Page} · {note.Kind}" + (note.Seen > _seenUntil ? " · nueva" : ""),
                Opacity = 0.75,
                FontSize = 12,
            });
            panel.Children.Add(new TextBlock { Text = note?.Text ?? "", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            return panel;
        });
        UpdateSeenTip();

        MacIcons.WithIcon(bases, "DatabaseOutline");
        MacIcons.Iconize(seen, "EyeCheckOutline");
        MacIcons.Iconize(refresh, "Refresh");
        MacIcons.WithIcon(export, "TrayArrowDown");
        MacIcons.WithIcon(_cancel, "StopCircleOutline");
        var toolbar = MacIcons.Bar(_scope, bases, MacIcons.Separator(), _kind, _filter, _newOnly, MacIcons.Separator(), seen, refresh, export);
        var statusBar = new DockPanel { Margin = new Avalonia.Thickness(12, 4, 12, 10) };
        DockPanel.SetDock(_cancel, Dock.Right);
        statusBar.Children.Add(_cancel);
        statusBar.Children.Add(_status);
        _list.Margin = new Avalonia.Thickness(0, 6, 0, 0);
        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);
        root.Children.Add(_list);
        Content = root;
        Opened += (_, _) => { StartScan(); _filter.Focus(); };
        Closed += (_, _) => _scan?.Cancel();
    }

    private bool Scanning => _cancel.IsVisible;

    private void SetScope(int index)
    {
        _settingScope = true;
        try { _scope.SelectedIndex = index; }
        finally { _settingScope = false; }
        _scopeBefore = index;
    }

    private IEnumerable<string> Folders() => _scope.SelectedIndex switch
    {
        0 => _callbacks.CurrentFolder() is { } folder ? new[] { folder } : Array.Empty<string>(),
        1 => new[] { _callbacks.Inbox() },
        2 => _callbacks.ChosenBases(),
        _ => _callbacks.Bases().Select(b => b.Root).Append(_callbacks.Inbox()),
    };

    /// <summary>Asks which bases to read; false when cancelled or none was ticked.</summary>
    private async Task<bool> ChooseBasesAsync()
    {
        var picked = await new PickBasesDialog(_callbacks.Bases(), _callbacks.ChosenBases()).ShowDialog<List<string>?>(this);
        if (picked is null || picked.Count == 0) return false;
        _callbacks.SetChosenBases(picked);
        return true;
    }

    private void StartScan()
    {
        _scan?.Cancel();
        var source = _scan = new CancellationTokenSource();
        _notes.Clear();
        _newCount = 0;
        _pdfsDone = _pdfsTotal = 0;
        _cancel.IsVisible = true;
        RefreshView();
        _ = ScanAsync(Folders().ToList(), source);
    }

    private async Task ScanAsync(List<string> folders, CancellationTokenSource source)
    {
        try
        {
            await AnnotationCatalog.ScanAsync(_callbacks.DataDirectory, folders, _callbacks.MayRead, _callbacks.Placeholders,
                found => Dispatcher.UIThread.Post(() =>
                {
                    if (source != _scan) return;
                    foreach (var note in found) { _notes.Add(note); if (note.Seen > _seenUntil) _newCount++; }
                    if (!_refreshSoon.IsEnabled) _refreshSoon.Start();
                }),
                (done, total) => Dispatcher.UIThread.Post(() =>
                {
                    if (source != _scan) return;
                    _pdfsDone = done;
                    _pdfsTotal = total;
                    ShowStatus();
                }),
                source.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MacAppLog.Warn("Anotaciones: la lectura falló: " + ex.Message); }
        finally
        {
            if (source == _scan)
            {
                _cancel.IsVisible = false;
                RefreshView();
                if (_notes.Count == 0)
                    _status.Text = source.IsCancellationRequested ? "Lectura detenida." : $"No hay anotaciones en estos PDF ({_pdfsTotal} leídos).";
            }
        }
    }

    private bool Matches(CatalogNote note)
    {
        if (_newOnly.IsChecked == true && note.Seen <= _seenUntil) return false;
        var kind = Kinds[Math.Max(0, _kind.SelectedIndex)].Kind;
        if (kind is not null && note.Kind != kind) return false;
        var text = (_filter.Text ?? "").Trim();
        if (text.Length == 0) return true;
        // Every word must appear (in the text, the comment or the document name), without caring for accents or capitals
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => Contains(note.Text, word) || Contains(note.Document, word) || Contains(note.Kind, word));
    }

    private static bool Contains(string text, string word) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(text ?? "", word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private List<CatalogNote> Visible() => _notes.Where(Matches)
        .OrderBy(n => n.Document, StringComparer.CurrentCultureIgnoreCase).ThenBy(n => n.Path, StringComparer.Ordinal).ThenBy(n => n.Page).ToList();

    private void RefreshView()
    {
        var selected = _list.SelectedItem;
        var visible = Visible();
        _list.ItemsSource = visible;
        if (selected is CatalogNote note && visible.Contains(note)) _list.SelectedItem = note;
        ShowStatus(visible.Count);
    }

    private void ShowStatus(int? shown = null)
    {
        var count = shown ?? (_list.ItemsSource as IReadOnlyCollection<CatalogNote>)?.Count ?? 0;
        var documents = _notes.Select(n => n.Path).Distinct().Count();
        _status.Text = (Scanning ? $"Leyendo los PDF: {_pdfsDone} de {_pdfsTotal} · " : "") +
                       count + (count == 1 ? " anotación" : " anotaciones") + (count != _notes.Count ? $" de {_notes.Count}" : "") +
                       $" en {documents} PDF" + (_newCount > 0 ? $" · {_newCount} {(_newCount == 1 ? "nueva" : "nuevas")}" : "");
    }

    private void UpdateSeenTip() => ToolTip.SetTip(_newOnly, _seenUntil == 0
        ? "Solo las anotaciones que han aparecido desde que Scrinium empezó a anotar cuándo se ven por primera vez. Aún no se ha exportado ninguna vez."
        : "Solo las anotaciones que han aparecido después de la última exportación o de marcarlas como vistas (" +
          new DateTime(_seenUntil, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm") + ").");

    /// <summary>Everything found so far counts as seen from now on (what is read later, or changes in a PDF, is new again). Only when the reading is complete.</summary>
    private void MarkAllSeen()
    {
        if (Scanning) { _status.Text = "Espera a que termine la lectura para marcar como vistas."; return; }
        AdvanceSeen();
        RefreshView();
        _status.Text = "Todas las anotaciones se han marcado como vistas. " + _status.Text;
    }

    private void AdvanceSeen()
    {
        var latest = _notes.Count == 0 ? 0 : _notes.Max(n => n.Seen);
        if (latest > _seenUntil) { _seenUntil = latest; _callbacks.SetSeenUntil(latest); }
        _newCount = _notes.Count(n => n.Seen > _seenUntil);
        UpdateSeenTip();
    }

    private void OpenSelected()
    {
        if (_list.SelectedItem is CatalogNote note && File.Exists(note.Path)) _callbacks.Open(note.Path, note.Page);
    }

    /// <summary>The notes in view, grouped by PDF, as a Markdown document in the Inbox.</summary>
    private void Export()
    {
        var items = Visible();
        if (items.Count == 0) { _status.Text = "No hay anotaciones que guardar."; return; }
        try
        {
            var md = new StringBuilder();
            md.Append("---\n").Append("generado: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append('\n')
              .Append("anotaciones: ").Append(items.Count).Append('\n');
            var filter = (_filter.Text ?? "").Trim();
            if (filter.Length > 0) md.Append("filtro: \"").Append(filter.Replace("\"", "'")).Append("\"\n");
            if (_newOnly.IsChecked == true) md.Append("solo_nuevas: sí\n");
            md.Append("---\n\n# Anotaciones de los PDF\n");
            // Every PDF gets a link (scrinium://doc/<id>) and each page a link to that page, so the note leads back to the document
            var ids = _callbacks.DocumentIds?.Invoke(items.Select(n => n.Path).Distinct().ToList()) ?? new Dictionary<string, string>();
            foreach (var document in items.GroupBy(n => n.Path))
            {
                ids.TryGetValue(document.Key, out var id);
                var name = Path.GetFileNameWithoutExtension(document.Key);
                md.Append("\n## ").Append(id is null ? name : $"[{name}]({MainWindow.ComposeDocLink(id, 0)})").Append("\n\n");
                foreach (var note in document.OrderBy(n => n.Page))
                {
                    md.Append("- ").Append(Scrinium.Search.Extraction.PdfAnnotations.ColorPrefix(note.Color)).Append(id is null ? $"p. {note.Page}" : $"[p. {note.Page}]({MainWindow.ComposeDocLink(id, note.Page)})").Append(" — **").Append(note.Kind).Append(":**");
                    if (note.Quote.Length > 0) md.Append(" «").Append(note.Quote).Append('»');
                    if (note.Comment.Length > 0) md.Append(note.Quote.Length > 0 ? "  \n  Comentario: " : " ").Append(note.Comment);
                    md.Append('\n');
                }
            }

            var inbox = _callbacks.Inbox();
            Directory.CreateDirectory(inbox);
            var stem = (_newOnly.IsChecked == true ? "Anotaciones nuevas - " : "Anotaciones - ") + DateTime.Now.ToString("yyyy-MM-dd HH.mm");
            var target = Path.Combine(inbox, stem + ".md");
            for (var copy = 2; File.Exists(target); copy++) target = Path.Combine(inbox, $"{stem} ({copy}).md");
            var staging = Path.Combine(inbox, "~" + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(staging, md.ToString(), new UTF8Encoding(false));
            File.Move(staging, target);
            _callbacks.Exported(target);

            // What was exported counts as seen, but only when the export held every new note (no text or kind filter) and the reading had finished
            var complete = filter.Length == 0 && _kind.SelectedIndex <= 0 && !Scanning;
            if (complete)
            {
                AdvanceSeen();
                RefreshView();
                _status.Text = $"{items.Count} anotaciones guardadas en el Inbox: {Path.GetFileName(target)}. Quedan marcadas como vistas.";
            }
            else _status.Text = $"{items.Count} anotaciones guardadas en el Inbox: {Path.GetFileName(target)}. (Con filtros activos o la lectura sin terminar no se marcan como vistas.)";
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar: " + ex.Message; }
    }
}

/// <summary>Which bases «Anotaciones de los PDF» reads: a tick per base. Null when cancelled.</summary>
internal sealed class PickBasesDialog : Window
{
    public PickBasesDialog(IReadOnlyList<(string Name, string Root)> bases, IReadOnlyCollection<string> chosen)
    {
        Title = "Elegir bases";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var boxes = bases.Select(b => new CheckBox
        {
            Content = $"{b.Name}  ({b.Root})",
            Tag = b.Root,
            IsChecked = chosen.Contains(b.Root, PathSemantics.Comparer),
        }).ToList();
        var list = new StackPanel { Spacing = 4 };
        foreach (var box in boxes) list.Children.Add(box);
        var ok = new Button { Content = "Aceptar" };
        var cancel = new Button { Content = "Cancelar" };
        ok.Click += (_, _) => Close(boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag!).ToList());
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = bases.Count == 0 ? "No hay bases configuradas." : "Bases cuyas anotaciones se leen:" });
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 360 });
        panel.Children.Add(buttons);
        Content = panel;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(null); } };
    }
}
