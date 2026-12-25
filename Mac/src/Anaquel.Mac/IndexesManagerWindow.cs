using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Scrinium.Search;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

/// <summary>Displays every configured index and supports selected, sequential updates and rebuilds.</summary>
internal sealed class IndexesManagerWindow : Window
{
    private sealed class Row
    {
        public required IndexDefinition Definition { get; init; }
        public required TextBlock Documents { get; init; }
        public required TextBlock Updated { get; init; }
        public required TextBlock Status { get; init; }
        public required ListBoxItem Item { get; init; }
    }

    private readonly IReadOnlyList<IndexDefinition> _definitions;
    private readonly Func<IndexDefinition, string> _indexPath;
    private readonly Func<IndexDefinition, bool, IProgress<IndexProgress>, CancellationToken, Task<IndexUpdateResult>> _update;
    private readonly SemaphoreSlim _updateLock;
    private readonly ListBox _rows = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 14 };
    private readonly TextBlock _phase = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer _logScroll = new() { Height = 110, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    private readonly Button _updateSelected = new() { Content = "Actualizar seleccionados" };
    private readonly Button _updateAll = new() { Content = "Actualizar todos" };
    private readonly Button _rebuild = new() { Content = "Reconstruir seleccionados" };
    private readonly Button _pause = new() { Content = "Pausar", IsEnabled = false };
    private readonly Button _thumbnails = new() { Content = "Completar miniaturas" };
    private readonly Button _redoThumbnails = new() { Content = "Rehacer miniaturas" };
    private readonly Func<IndexDefinition, bool, IProgress<IndexProgress>, CancellationToken, Task<Scrinium.Core.ThumbnailPassResult?>>? _updateThumbnails;
    private readonly List<Row> _rowData = new();
    private CancellationTokenSource? _cancellation;
    private bool _running;
    private bool _closeAfterPause;

    public IndexesManagerWindow(IReadOnlyList<IndexDefinition> definitions,
        Func<IndexDefinition, string> indexPath,
        Func<IndexDefinition, bool, IProgress<IndexProgress>, CancellationToken, Task<IndexUpdateResult>> update,
        SemaphoreSlim updateLock,
        Func<IndexDefinition, bool, IProgress<IndexProgress>, CancellationToken, Task<Scrinium.Core.ThumbnailPassResult?>>? updateThumbnails = null)
    {
        _updateThumbnails = updateThumbnails;
        _definitions = definitions;
        _indexPath = indexPath;
        _update = update;
        _updateLock = updateLock;
        Title = "Índices de búsqueda";
        Width = 940;
        Height = 640;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var explanation = new TextBlock
        {
            Text = "Cada base configurada y el Inbox local tienen su propio índice. Puedes actualizar o reconstruir varios en secuencia; al pausar, el trabajo ya guardado se conserva.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 8),
        };
        var list = new DockPanel();
        var header = CreateHeader();
        DockPanel.SetDock(header, Dock.Top);
        list.Children.Add(header);
        list.Children.Add(_rows);

        MacIcons.WithIcon(_updateSelected, "DatabaseRefresh");
        MacIcons.WithIcon(_updateAll, "DatabaseSync");
        MacIcons.WithIcon(_rebuild, "DatabaseCog");
        MacIcons.WithIcon(_pause, "Pause", label => label.StartsWith("Reanudar", StringComparison.Ordinal) ? "Play" : null);
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Margin = new Avalonia.Thickness(0, 8) };
        actions.Children.Add(_updateSelected);
        actions.Children.Add(_updateAll);
        actions.Children.Add(_rebuild);
        if (_updateThumbnails is not null)
        {
            ToolTip.SetTip(_thumbnails, "Hace las miniaturas de PDF y ePub que falten (también las que fallaron) y quita las de ficheros que ya no están. De los seleccionados, o de todos si no hay selección");
            ToolTip.SetTip(_redoThumbnails, "Borra las miniaturas de los índices seleccionados y las vuelve a hacer todas");
            actions.Children.Add(_thumbnails);
            actions.Children.Add(_redoThumbnails);
            _thumbnails.Click += async (_, _) => await RunThumbnailsAsync(SelectedOrAllDefinitions(GetSelectedDefinitions(), _definitions), redo: false);
            _redoThumbnails.Click += async (_, _) =>
            {
                var selected = GetSelectedDefinitions();
                if (selected.Length == 0) { _phase.Text = "Selecciona al menos un índice para rehacer sus miniaturas."; return; }
                await RunThumbnailsAsync(selected, redo: true);
            };
        }
        actions.Children.Add(_pause);
        _updateSelected.Click += async (_, _) => await RunAsync(SelectedOrAllDefinitions(GetSelectedDefinitions(), _definitions), rebuild: false);
        _updateAll.Click += async (_, _) => await RunAsync(_definitions, rebuild: false);
        _rebuild.Click += async (_, _) => await RebuildSelectedAsync();
        _pause.Click += (_, _) => RequestPause();

        var footer = new StackPanel { Spacing = 6 };
        footer.Children.Add(actions);
        footer.Children.Add(_progress);
        footer.Children.Add(_phase);
        _logScroll.Content = _log;
        footer.Children.Add(_logScroll);
        var close = new Button { Content = "Cerrar", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
        close.Click += (_, _) => Close();

        var root = new DockPanel { Margin = new Avalonia.Thickness(14) };
        var top = new StackPanel();
        top.Children.Add(explanation);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(list);
        Content = root;
        Closing += OnClosing;
        Reload();
    }

    private Control CreateHeader()
    {
        var grid = new Grid { Margin = new Avalonia.Thickness(8, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition(2, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(3, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(0.8, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(1.2, GridUnitType.Star));
        AddHeaderCell(grid, "Base", 0);
        AddHeaderCell(grid, "Carpeta", 1);
        AddHeaderCell(grid, "Documentos", 2);
        AddHeaderCell(grid, "Última actualización", 3);
        AddHeaderCell(grid, "Estado", 4);
        return grid;
    }

    private static void AddHeaderCell(Grid grid, string text, int column)
    {
        var label = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, column);
        grid.Children.Add(label);
    }

    private void Reload()
    {
        _rows.Items.Clear();
        _rowData.Clear();
        foreach (var definition in _definitions)
        {
            var docs = new TextBlock { Text = "—", TextTrimming = TextTrimming.CharacterEllipsis };
            var updated = new TextBlock { Text = "nunca", TextTrimming = TextTrimming.CharacterEllipsis };
            var status = new TextBlock { Text = Directory.Exists(definition.BaseRoot) ? "Listo" : "Carpeta ausente", TextTrimming = TextTrimming.CharacterEllipsis };
            var grid = new Grid { Margin = new Avalonia.Thickness(8, 7) };
            grid.ColumnDefinitions.Add(new ColumnDefinition(2, GridUnitType.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(3, GridUnitType.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(0.8, GridUnitType.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(1.2, GridUnitType.Star));
            AddCell(grid, definition.Name, 0, bold: true);
            AddCell(grid, definition.BaseRoot, 1);
            AddCell(grid, docs, 2);
            AddCell(grid, updated, 3);
            AddCell(grid, status, 4);
            var item = new ListBoxItem { Content = grid, Tag = definition };
            _rows.Items.Add(item);
            _rowData.Add(new Row { Definition = definition, Documents = docs, Updated = updated, Status = status, Item = item });
            RefreshMetadata(_rowData[^1]);
        }
        _phase.Text = _definitions.Count == 0 ? "No hay carpetas configuradas." : "Selecciona uno o varios índices.";
    }

    private static void AddCell(Grid grid, string text, int column, bool bold = false)
    {
        AddCell(grid, new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal }, column);
    }

    private static void AddCell(Grid grid, Control control, int column)
    {
        control.Margin = new Avalonia.Thickness(4, 0);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private void RefreshMetadata(Row row)
    {
        var meta = IndexMetadata.TryLoad(_indexPath(row.Definition));
        row.Documents.Text = meta?.DocumentCount.ToString() ?? "—";
        row.Updated.Text = meta is null ? "nunca" : meta.LastUpdatedUtc.ToLocalTime().ToString("g");
    }

    private IndexDefinition[] GetSelectedDefinitions() =>
        _rows.SelectedItems?.OfType<ListBoxItem>().Select(item => item.Tag).OfType<IndexDefinition>().ToArray()
        ?? Array.Empty<IndexDefinition>();

    internal static T[] SelectedOrAllDefinitions<T>(IReadOnlyList<T> selected, IReadOnlyList<T> all) =>
        selected.Count == 0 ? all.ToArray() : selected.ToArray();

    private async Task RebuildSelectedAsync()
    {
        var selected = GetSelectedDefinitions();
        if (selected.Length == 0) { _phase.Text = "Selecciona al menos un índice para reconstruir."; return; }
        var prompt = new Window { Title = "Reconstruir índices", Width = 480, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var stack = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(18) };
        stack.Children.Add(new TextBlock { Text = $"Se borrarán y volverán a crear {selected.Length} índice(s):\n\n{string.Join("\n", selected.Select(item => item.Name))}\n\nEl contenido de las carpetas no se modifica.", TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancelar" };
        var rebuild = new Button { Content = "Reconstruir" };
        cancel.Click += (_, _) => prompt.Close(false);
        rebuild.Click += (_, _) => prompt.Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(rebuild);
        stack.Children.Add(buttons);
        prompt.Content = stack;
        if (await prompt.ShowDialog<bool>(this) == true) await RunAsync(selected, rebuild: true);
    }

    private async Task RunAsync(IReadOnlyList<IndexDefinition> definitions, bool rebuild)
    {
        if (_running) return;
        if (definitions.Count == 0)
        {
            _phase.Text = "No hay índices configurados para actualizar.";
            return;
        }
        if (!await _updateLock.WaitAsync(0)) { _phase.Text = "Ya hay otra actualización de índices en curso."; return; }
        _running = true;
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        SetBusy(true);
        var completed = 0;
        var failures = 0;
        Append($"{(rebuild ? "Reconstrucción" : "Actualización")} de {definitions.Count} índice(s).");
        MacAppLog.Info($"Gestor de índices: comienza {(rebuild ? "reconstrucción" : "actualización")} de {definitions.Count} índice(s).");
        try
        {
            for (var index = 0; index < definitions.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var definition = definitions[index];
                var row = _rowData.FirstOrDefault(candidate => ReferenceEquals(candidate.Definition, definition));
                if (!Directory.Exists(definition.BaseRoot))
                {
                    if (row is not null) row.Status.Text = "Carpeta ausente";
                    Append($"Omitido «{definition.Name}»: la carpeta no está disponible.");
                    MacAppLog.Warn($"Gestor de índices: se omitió «{definition.Name}» porque falta su carpeta raíz.");
                    continue;
                }
                if (row is not null) row.Status.Text = rebuild ? "Reconstruyendo…" : "Actualizando…";
                Append($"{(rebuild ? "Reconstruyendo" : "Actualizando")} «{definition.Name}» ({index + 1}/{definitions.Count}).");
                var progress = new Progress<IndexProgress>(value =>
                {
                    _progress.Value = value.Total > 0 ? (double)value.Processed / value.Total : 0;
                    _phase.Text = $"{definition.Name}: {value.Phase}" + (value.Total > 0 ? $" {value.Processed}/{value.Total}" : "") +
                                  (value.CurrentFile is null ? "" : " — " + Path.GetFileName(value.CurrentFile));
                });
                try
                {
                    var result = await _update(definition, rebuild, progress, token);
                    completed++;
                    if (row is not null)
                    {
                        RefreshMetadata(row);
                        row.Status.Text = result.Failures.Count == 0 ? "Listo" : "Con avisos";
                    }
                    Append("  " + result);
                    foreach (var failure in result.Failures.Take(5)) Append("  aviso: " + failure);
                    if (result.Failures.Count > 5) Append($"  … y {result.Failures.Count - 5} avisos más.");
                    if (result.Failures.Count > 0)
                        MacAppLog.Warn($"Gestor de índices: «{definition.Name}» terminó con {result.Failures.Count} aviso(s).");
                }
                catch (OperationCanceledException)
                {
                    if (row is not null)
                    {
                        RefreshMetadata(row);
                        row.Status.Text = "En pausa";
                    }
                    throw;
                }
                catch (Exception ex)
                {
                    failures++;
                    if (row is not null) row.Status.Text = "Error";
                    Append($"  Error en «{definition.Name}»: {ex.Message}");
                    MacAppLog.Error($"Gestor de índices: error en «{definition.Name}» ({ex.GetType().Name}).");
                }
            }
        }
        catch (OperationCanceledException) { Append("Pausado; el trabajo ya guardado se conserva."); }
        finally
        {
            _progress.Value = 0;
            _phase.Text = token.IsCancellationRequested
                ? $"En pausa ({completed} índice(s) completados); el próximo proceso continuará con lo guardado."
                : $"Terminado: {completed} completados" + (failures == 0 ? "." : $", {failures} con errores.");
            if (token.IsCancellationRequested) MacAppLog.Warn($"Gestor de índices: pausado tras {completed} índice(s).");
            else MacAppLog.Info($"Gestor de índices: finalizado; {completed} índice(s) completados, {failures} con errores.");
            _cancellation.Dispose();
            _cancellation = null;
            _running = false;
            SetBusy(false);
            _updateLock.Release();
            if (_closeAfterPause) Close(true);
        }
    }

    /// <summary>«Completar miniaturas» (what is missing, failed or gone) and «Rehacer miniaturas» (all again), one index after another, with the same pause.</summary>
    private async Task RunThumbnailsAsync(IReadOnlyList<IndexDefinition> definitions, bool redo)
    {
        if (_running || _updateThumbnails is null || definitions.Count == 0) return;
        if (!await _updateLock.WaitAsync(0)) { _phase.Text = "Ya hay otra actualización de índices en curso."; return; }
        _running = true;
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        SetBusy(true);
        try
        {
            foreach (var definition in definitions)
            {
                token.ThrowIfCancellationRequested();
                var row = _rowData.FirstOrDefault(candidate => ReferenceEquals(candidate.Definition, definition));
                if (row is not null) row.Status.Text = "Miniaturas…";
                Append($"{(redo ? "Rehaciendo" : "Completando")} las miniaturas de «{definition.Name}».");
                var progress = new Progress<IndexProgress>(value =>
                {
                    _progress.Value = value.Total > 0 ? (double)value.Processed / value.Total : 0;
                    _phase.Text = $"{definition.Name}: {value.Phase}" + (value.Total > 0 ? $" {value.Processed}/{value.Total}" : "") +
                                  (value.CurrentFile is null ? "" : " — " + Path.GetFileName(value.CurrentFile));
                });
                try
                {
                    var result = await _updateThumbnails(definition, redo, progress, token);
                    if (result is null) { Append("  sin índice todavía: créalo primero."); if (row is not null) row.Status.Text = ""; continue; }
                    Append("  " + result);
                    foreach (var failure in result.Failures.Take(5)) Append("  sin miniatura: " + failure);
                    if (row is not null) row.Status.Text = result.Failed == 0 ? "Listo" : "Con avisos";
                }
                catch (OperationCanceledException) { if (row is not null) row.Status.Text = "En pausa"; throw; }
                catch (Exception ex)
                {
                    if (row is not null) row.Status.Text = "Error";
                    Append($"  Error en «{definition.Name}»: {ex.Message}");
                    MacAppLog.Error($"Miniaturas: error en «{definition.Name}» ({ex.GetType().Name}).");
                }
            }
        }
        catch (OperationCanceledException) { Append("Pausado; las miniaturas hechas quedan guardadas."); }
        finally
        {
            _progress.Value = 0;
            _phase.Text = token.IsCancellationRequested ? "En pausa: las miniaturas hechas están guardadas; «Completar miniaturas» sigue." : "Terminado.";
            _cancellation.Dispose();
            _cancellation = null;
            _running = false;
            SetBusy(false);
            _updateLock.Release();
            if (_closeAfterPause) Close(true);
        }
    }

    private void RequestPause()
    {
        _cancellation?.Cancel();
        _pause.IsEnabled = false;
        _phase.Text = "Pausando… se conserva el trabajo guardado.";
    }

    private void SetBusy(bool busy)
    {
        _updateSelected.IsEnabled = _updateAll.IsEnabled = _rebuild.IsEnabled = _thumbnails.IsEnabled = _redoThumbnails.IsEnabled = !busy;
        _pause.IsEnabled = busy;
    }

    private void Append(string value)
    {
        _log.Text += DateTime.Now.ToString("HH:mm:ss") + "  " + value + Environment.NewLine;
        if (_log.Text.Length > 30_000) _log.Text = _log.Text[^24_000..];
        _log.CaretIndex = _log.Text.Length;
        _logScroll.Offset = new Avalonia.Vector(0, _logScroll.Extent.Height);
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_running) return;
        e.Cancel = true;
        _closeAfterPause = true;
        RequestPause();
    }
}
