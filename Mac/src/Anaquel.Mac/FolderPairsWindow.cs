using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Scrinium.Core;

namespace Anaquel.Mac;

/// <summary>
/// Herramientas ▸ Carpetas emparejadas…: the pairs of folders of this Mac that FolderSyncService keeps with the same files. Every change is saved at once
/// (through <c>save</c>), as the pair list is what the service watches.
/// </summary>
internal sealed class FolderPairsWindow : Window
{
    private sealed class Row
    {
        public required FolderPair Pair { get; init; }
        public string Status { get; set; } = "";
    }

    private readonly string _dataDirectory;
    private readonly FolderSyncService _service;
    private readonly Action<List<FolderPair>, int, int> _save;
    private readonly Action<FolderSyncResult> _afterManual;
    private readonly List<FolderPair> _pairs;
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBox _minutes = new() { Width = 80 };
    private readonly TextBox _maxDeletes = new() { Width = 80 };
    private readonly TextBlock _status = new();
    private readonly Button _edit = new() { Content = "Editar…" };
    private readonly Button _remove = new() { Content = "Quitar" };
    private readonly Button _run = new() { Content = "Sincronizar ahora" };
    private readonly Button _preview = new() { Content = "Ver qué haría" };
    private bool _busy;

    public FolderPairsWindow(string dataDirectory, IEnumerable<FolderPair> pairs, int minutes, int maxDeletes, FolderSyncService service,
        Action<List<FolderPair>, int, int> save, Action<FolderSyncResult> afterManual)
    {
        _dataDirectory = dataDirectory;
        _service = service;
        _save = save;
        _afterManual = afterManual;
        _pairs = pairs.Select(p => p.Clone()).ToList();
        Title = "Carpetas emparejadas";
        Width = 780;
        Height = 560;
        MinWidth = 600;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _list.ItemTemplate = new FuncDataTemplate<Row>((row, _) =>
        {
            var panel = new StackPanel { Spacing = 2, Margin = new Thickness(2, 4) };
            if (row is null) return panel;
            panel.Children.Add(new TextBlock { Text = row.Pair.Title + (row.Pair.Enabled ? "" : "  (en pausa)"), FontWeight = FontWeight.SemiBold });
            panel.Children.Add(new TextBlock { Text = "A: " + row.Pair.Left, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(new TextBlock { Text = (row.Pair.OneWay ? "B (copia de A): " : "B: ") + row.Pair.Right, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(new TextBlock { Text = row.Status, Opacity = 0.65, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return panel;
        });
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += async (_, _) => await EditAsync();
        _minutes.Text = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _minutes.LostFocus += (_, _) => SaveMinutes();
        _maxDeletes.Text = maxDeletes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _maxDeletes.LostFocus += (_, _) => SaveMinutes();

        var add = new Button { Content = "Añadir…" };
        add.Click += async (_, _) => await AddAsync();
        _edit.Click += async (_, _) => await EditAsync();
        _remove.Click += (_, _) => Remove();
        _run.Click += async (_, _) => await RunAsync(dryRun: false);
        _preview.Click += async (_, _) => await RunAsync(dryRun: true);

        var page = MacDialogLayout.Page();
        page.Children.Add(MacDialogLayout.Note("Dos carpetas de este Mac con los mismos ficheros: lo que cambia en una pasa a la otra unos segundos después, mientras Scrinium esté abierto. "
            + "Pueden ser bases, carpetas dentro de ellas o carpetas externas. Lo borrado va a la Papelera; si un fichero cambió en las dos, se conservan las dos versiones."));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(add);
        buttons.Children.Add(_edit);
        buttons.Children.Add(_remove);
        buttons.Children.Add(new Border { Width = 12 });
        buttons.Children.Add(_preview);
        buttons.Children.Add(_run);
        page.Children.Add(buttons);
        page.Children.Add(MacDialogLayout.Labeled("Revisar además cada (minutos, 0 = solo al cambiar algo)", _minutes, 380));
        page.Children.Add(MacDialogLayout.Labeled("Pedir sincronizar a mano si una pasada borraría más de (ficheros)", _maxDeletes, 380));
        page.Children.Add(MacDialogLayout.Note("Solo en este Mac. También se pide si se borraría más de la mitad de los ficheros de la pareja."));

        var close = new Button { Content = "Cerrar" };
        close.Click += (_, _) => Close();
        close.IsCancel = true;
        var footer = new DockPanel { Margin = new Thickness(18, 10, 18, 16) };
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(0, 0, 12, 0);
        footer.Children.Add(_status);
        var root = new DockPanel();
        DockPanel.SetDock(page, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(page);
        root.Children.Add(footer);
        _list.Margin = new Thickness(18, 0, 18, 0);
        root.Children.Add(_list);
        Content = root;

        _service.Completed += OnCompleted;
        Closed += (_, _) => { _service.Completed -= OnCompleted; SaveMinutes(); };
        Fill();
    }

    private void OnCompleted(FolderSyncResult result) => Dispatcher.UIThread.Post(() => Fill(result.Pair.Id));

    private Row? Selected => _list.SelectedItem as Row;

    private void Fill(string? keepId = null)
    {
        keepId ??= Selected?.Pair.Id;
        var rows = _pairs.Select(p => new Row { Pair = p, Status = StatusOf(p) }).ToList();
        _list.ItemsSource = rows;
        _list.SelectedItem = rows.FirstOrDefault(r => r.Pair.Id == keepId) ?? rows.FirstOrDefault();
        if (rows.Count == 0) _status.Text = "No hay ninguna pareja. Pulsa «Añadir…».";
        UpdateButtons();
    }

    private string StatusOf(FolderPair pair)
    {
        if (_service.IsRunning(pair.Id)) return "Sincronizando…";
        var last = _service.LastResult(pair.Id);
        if (last is not null) return "Última pasada: " + last.When.ToString("HH:mm") + " · " + last.Summary;
        var when = FolderSync.LastSync(_dataDirectory, pair);
        return when is null ? "Aún no se ha sincronizado." : "Última sincronización: " + when.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    }

    private void UpdateButtons()
    {
        var has = Selected is not null;
        _edit.IsEnabled = _remove.IsEnabled = has && !_busy;
        _run.IsEnabled = _preview.IsEnabled = has && !_busy;
    }

    private int Minutes => int.TryParse(_minutes.Text, out var value) ? Math.Clamp(value, 0, 24 * 60) : 15;

    private int MaxDeletes => int.TryParse(_maxDeletes.Text, out var value) ? FolderSyncOptions.ClampMaxDeletes(value) : FolderSyncOptions.DefaultMaxDeletes;

    private void SaveMinutes() => _save(_pairs.Select(p => p.Clone()).ToList(), Minutes, MaxDeletes);

    private void Persist()
    {
        _save(_pairs.Select(p => p.Clone()).ToList(), Minutes, MaxDeletes);
        Fill();
    }

    private async Task AddAsync()
    {
        var pair = await new FolderPairDialog(new FolderPair(), _pairs, _dataDirectory, adding: true).ShowDialog<FolderPair?>(this);
        if (pair is null) return;
        _pairs.Add(pair);
        Persist();
        _list.SelectedItem = (_list.ItemsSource as IEnumerable<Row>)?.FirstOrDefault(r => r.Pair.Id == pair.Id);
        _status.Text = "Pareja añadida. La primera sincronización junta las dos carpetas sin borrar nada; pulsa «Ver qué haría» para verlo antes, o espera unos segundos.";
    }

    private async Task EditAsync()
    {
        if (Selected is not { } row || _busy) return;
        var edited = await new FolderPairDialog(row.Pair.Clone(), _pairs, _dataDirectory, adding: false).ShowDialog<FolderPair?>(this);
        if (edited is null) return;
        var index = _pairs.FindIndex(p => p.Id == edited.Id);
        if (index < 0) return;
        _pairs[index] = edited;
        Persist();
        _status.Text = "Guardado.";
    }

    private void Remove()
    {
        if (Selected is not { } row || _busy) return;
        _pairs.RemoveAll(p => p.Id == row.Pair.Id);
        FolderSync.ForgetState(_dataDirectory, row.Pair);
        Persist();
        _status.Text = "Pareja quitada. Las carpetas y sus ficheros siguen como estaban.";
    }

    private async Task RunAsync(bool dryRun)
    {
        if (Selected is not { } row || _busy) return;
        var problem = FolderSync.Problem(row.Pair, _pairs, _dataDirectory);
        if (problem is not null) { _status.Text = problem; return; }
        _busy = true;
        UpdateButtons();
        _status.Text = dryRun ? "Calculando…" : "Sincronizando «" + row.Pair.Title + "»…";
        try
        {
            var result = await _service.RunAsync(row.Pair, manual: true, dryRun: dryRun);
            if (!dryRun && result.Aborted && result.NeedsDeleteConfirmation)
            {
                var preview = await _service.RunAsync(row.Pair, manual: true, allowManyDeletes: true, dryRun: true);
                var deletions = preview.Changes.Where(c => c.StartsWith("Papelera", StringComparison.Ordinal)).ToList();
                var accepted = await ConfirmDialog.AskAsync(this, "¿Enviar " + deletions.Count + " ficheros a la Papelera?",
                    result.AbortReason + "\n\n" + string.Join("\n", deletions.Take(40)) + (deletions.Count > 40 ? "\n… y " + (deletions.Count - 40) + " más" : ""),
                    "Enviar a la Papelera");
                if (accepted) result = await _service.RunAsync(row.Pair, manual: true, allowManyDeletes: true);
            }
            if (dryRun)
            {
                var lines = result.Aborted ? new List<string> { result.AbortReason } : result.Changes;
                await ConfirmDialog.ShowAsync(this, "Lo que haría «" + row.Pair.Title + "»",
                    lines.Count == 0 ? "Nada: las dos carpetas están al día." : string.Join("\n", lines.Take(200)) + (lines.Count > 200 ? "\n… y " + (lines.Count - 200) + " más" : ""));
                _status.Text = "No se ha cambiado nada.";
            }
            else
            {
                _status.Text = "«" + row.Pair.Title + "»: " + result.Summary + (result.Problems.Count > 0 ? " — " + result.Problems[0] : "");
                _afterManual(result);
            }
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo sincronizar: " + ex.Message;
        }
        finally
        {
            _busy = false;
            Fill(row.Pair.Id);
        }
    }
}

/// <summary>Adding or changing one pair: its name, the two folders and the direction.</summary>
internal sealed class FolderPairDialog : Window
{
    private static readonly string[] Modes = { "En los dos sentidos", "Solo de A a B (B es una copia de A)" };
    private readonly TextBox _name = new() { PlaceholderText = "Vacío: los nombres de las carpetas" };
    private readonly TextBox _left = new() { PlaceholderText = "/Users/…" };
    private readonly TextBox _right = new() { PlaceholderText = "/Volumes/…" };
    private readonly ComboBox _mode = new() { ItemsSource = Modes, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _enabled = new() { Content = "Activa (desmárcala para dejarla en pausa sin quitarla)" };
    private readonly TextBlock _status = new();
    private readonly FolderPair _pair;
    private readonly IReadOnlyList<FolderPair> _others;
    private readonly string _dataDirectory;

    public FolderPairDialog(FolderPair pair, IReadOnlyList<FolderPair> others, string dataDirectory, bool adding)
    {
        _pair = pair;
        _others = others;
        _dataDirectory = dataDirectory;
        Title = adding ? "Nueva pareja de carpetas" : "Pareja de carpetas";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _name.Text = pair.Name;
        _left.Text = pair.Left;
        _right.Text = pair.Right;
        _mode.SelectedIndex = pair.OneWay ? 1 : 0;
        _enabled.IsChecked = pair.Enabled;

        var page = MacDialogLayout.Page();
        page.Children.Add(MacDialogLayout.Labeled("Nombre", _name, 110));
        page.Children.Add(new TextBlock { Text = "Carpeta A" });
        page.Children.Add(MacDialogLayout.Fill(_left, PickButton(_left)));
        page.Children.Add(new TextBlock { Text = "Carpeta B" });
        page.Children.Add(MacDialogLayout.Fill(_right, PickButton(_right)));
        page.Children.Add(MacDialogLayout.Labeled("Sentido", _mode, 110));
        page.Children.Add(MacDialogLayout.Note("En los dos sentidos, lo nuevo, lo cambiado y lo borrado en cualquiera de las dos pasa a la otra. "
            + "«Solo de A a B» copia a B lo que cambia en A y quita de B lo que se borra en A; lo que solo está en B se queda allí y nunca pasa a A."));
        page.Children.Add(_enabled);
        page.Children.Add(MacDialogLayout.Note("No se copian ocultos (.DS_Store, ._…), temporales, enlaces, paquetes (.app, bases de DEVONthink…) ni lo que esté solo en la nube. "
            + "Si en una pasada hubiera que borrar muchos ficheros, se para y te lo pregunta al sincronizar a mano."));
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = adding ? "Añadir" : "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MacDialogLayout.MarkButtons(cancel, save);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        MacDialogLayout.Single(this, page, buttons, _status);
    }

    private Button PickButton(TextBox target)
    {
        var button = new Button { Content = "Elegir…" };
        button.Click += async (_, _) =>
        {
            var start = Directory.Exists(target.Text) ? await StorageProvider.TryGetFolderFromPathAsync(target.Text!) : null;
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, SuggestedStartLocation = start });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path)) target.Text = Path.TrimEndingDirectorySeparator(path);
        };
        return button;
    }

    private void Save()
    {
        var candidate = _pair.Clone();
        candidate.Name = _name.Text?.Trim() ?? "";
        candidate.Left = ExpandHome(_left.Text);
        candidate.Right = ExpandHome(_right.Text);
        candidate.OneWay = _mode.SelectedIndex == 1;
        candidate.Enabled = _enabled.IsChecked == true;
        var problem = FolderSync.Problem(candidate, _others, _dataDirectory);
        if (problem is not null) { _status.Text = problem; return; }
        candidate.Left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Left));
        candidate.Right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Right));
        Close(candidate);
    }

    private static string ExpandHome(string? path)
    {
        path = path?.Trim() ?? "";
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        return path;
    }
}

/// <summary>A message with a long text that can be read whole (scrolls), and either «Cerrar» or a question.</summary>
internal sealed class ConfirmDialog : Window
{
    private ConfirmDialog(string title, string text, string? accept)
    {
        Title = title;
        Width = 620;
        Height = 460;
        MinWidth = 420;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var page = MacDialogLayout.Page();
        page.Children.Add(new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (accept is null)
        {
            var close = new Button { Content = "Cerrar", IsDefault = true, IsCancel = true };
            close.Click += (_, _) => Close(false);
            buttons.Children.Add(close);
        }
        else
        {
            var cancel = new Button { Content = "Cancelar" };
            var ok = new Button { Content = accept };
            cancel.Click += (_, _) => Close(false);
            ok.Click += (_, _) => Close(true);
            MacDialogLayout.MarkButtons(cancel, ok);
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
        }
        MacDialogLayout.Single(this, page, buttons);
    }

    public static async Task<bool> AskAsync(Window owner, string title, string text, string accept) =>
        await new ConfirmDialog(title, text, accept).ShowDialog<bool>(owner);

    public static Task ShowAsync(Window owner, string title, string text) =>
        new ConfirmDialog(title, text, null).ShowDialog<bool>(owner);
}
