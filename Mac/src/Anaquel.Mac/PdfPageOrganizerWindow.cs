using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Scrinium.Search;

namespace Anaquel.Mac;

internal enum PdfPageOrganizerAction { Extract, RotateLeft, RotateRight, Rotate180, Arrange }

/// <summary>What to do with the PDF. For <see cref="PdfPageOrganizerAction.Arrange"/>, <c>Pages</c> is the whole new order (pages left out are missing) and <c>Picks</c> says which PDF each one comes from.</summary>
internal sealed record PdfPageOrganizerRequest(PdfPageOrganizerAction Action, IReadOnlyList<int> Pages, IReadOnlyList<PdfPagePick>? Picks = null, bool HasAddedPages = false);

/// <summary>
/// Thumbnail-based PDF page selection. The view can be reordered (dragging the thumbnails or with the arrows) and pages left out before a new PDF is
/// saved in that order (Anaquel 1.12.0–1.12.2). Pages of other PDFs can be put in, instead of some or between them. The source documents are never modified.
/// </summary>
internal sealed class PdfPageOrganizerWindow : Window
{
    private const double DragThreshold = 6;
    private const string SaveHint = "pulsa «Guardar en este orden» para crear el PDF.";

    private readonly string _path;
    private readonly int _pageCount;
    private readonly string? _password;
    private readonly MacVisionOcrProvider _renderer;
    private readonly Func<string, PdfPagesInfo> _inspect;
    private readonly PdfPageTable _table;
    private readonly CancellationTokenSource _closing = new();
    private readonly WrapPanel _pages = new() { ItemSpacing = 12, LineSpacing = 12 };
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _selectionLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _extract = new() { Content = "Extraer selección" };
    private readonly Button _left = new() { Content = "Girar 90° a la izquierda" };
    private readonly Button _right = new() { Content = "Girar 90° a la derecha" };
    private readonly Button _half = new() { Content = "Girar 180°" };
    private readonly Button _moveBack = new() { Content = "◀ Mover" };
    private readonly Button _moveForward = new() { Content = "Mover ▶" };
    private readonly Button _leaveOut = new() { Content = "Dejar fuera" };
    private readonly Button _saveOrder = new() { Content = "Guardar en este orden" };
    private readonly Button _replace = new() { Content = "Reemplazar por otro PDF…" };
    private readonly Button _insert = new() { Content = "Insertar otro PDF…" };
    private readonly List<Bitmap> _bitmaps = new();
    private readonly Dictionary<int, ToggleButton> _thumbs = new();
    private readonly Dictionary<int, Image> _images = new();
    private readonly Dictionary<int, Border> _marks = new();
    private int? _marked;
    private readonly HashSet<int> _selected = new();
    private List<int> _order;
    private int _selectionAnchor;
    private bool _settingSelection;
    private bool _busy;
    private bool _closeDecided;

    // Dragging: the pressed page and where; once it moves far enough the selection (or just that page) travels with the pointer
    private int? _pressedPage;
    private Avalonia.Point _pressedAt;
    private bool _dragging;

    public PdfPageOrganizerWindow(string path, int pageCount, MacVisionOcrProvider renderer, Func<string, PdfPagesInfo> inspect, string? password = null)
    {
        _inspect = inspect;
        _table = new PdfPageTable(path, pageCount);
        _path = path;
        _pageCount = pageCount;
        _password = password;
        _renderer = renderer;
        _order = Enumerable.Range(1, pageCount).ToList();
        _selected.UnionWith(PdfPageSelectionPolicy.Initial(pageCount));
        Title = "Organizar páginas — " + Path.GetFileName(path);
        Width = 1020;
        Height = 760;
        MinWidth = 680;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var selectAll = new Button { Content = "Seleccionar todas" };
        var selectNone = new Button { Content = "Quitar selección" };
        selectAll.Click += (_, _) => SetSelection(_order);
        selectNone.Click += (_, _) => SetSelection(Array.Empty<int>());
        ToolTip.SetTip(_moveBack, "Mover las páginas seleccionadas una posición hacia el principio (solo cambia esta vista hasta que guardes)");
        ToolTip.SetTip(_moveForward, "Mover las páginas seleccionadas una posición hacia el final");
        ToolTip.SetTip(_leaveOut, "Dejar fuera las páginas seleccionadas del PDF reordenado (no se borra nada del original)");
        ToolTip.SetTip(_saveOrder, "Guardar un PDF nuevo en el Inbox con las páginas que ves, en ese orden (el original no se modifica)");
        ToolTip.SetTip(_replace, "Poner las páginas de otro PDF en lugar de las seleccionadas. También puedes soltar el PDF en el centro de una miniatura");
        ToolTip.SetTip(_insert, "Añadir las páginas de otro PDF detrás de las seleccionadas, o al final. También puedes soltar el PDF entre dos miniaturas");
        _moveBack.Content = "Mover hacia el principio";
        _moveForward.Content = "Mover hacia el final";
        ToolTip.SetTip(_extract, "Extraer las páginas seleccionadas a un PDF nuevo en el Inbox");
        MacIcons.Iconize(selectAll, "SelectAll");
        MacIcons.Iconize(selectNone, "SelectionOff");
        MacIcons.Iconize(_left, "RotateLeft");
        MacIcons.Iconize(_right, "RotateRight");
        MacIcons.Iconize(_half, "Rotate360");
        MacIcons.Iconize(_moveBack, "ArrowLeft");
        MacIcons.Iconize(_moveForward, "ArrowRight");
        MacIcons.Iconize(_leaveOut, "EyeOffOutline");
        MacIcons.Iconize(_replace, "FileReplaceOutline");
        MacIcons.Iconize(_insert, "FilePlusOutline");
        MacIcons.WithIcon(_extract, "FileExportOutline");
        MacIcons.WithIcon(_saveOrder, "ContentSaveOutline");
        _selectionLabel.Margin = new Avalonia.Thickness(6, 0);
        var toolbar = MacIcons.Bar(selectAll, selectNone, _selectionLabel, MacIcons.Separator(), _left, _right, _half, MacIcons.Separator(),
            _moveBack, _moveForward, _leaveOut, MacIcons.Separator(), _replace, _insert, MacIcons.Separator(), _extract, _saveOrder);
        _extract.Click += (_, _) => Complete(PdfPageOrganizerAction.Extract);
        _left.Click += (_, _) => Complete(PdfPageOrganizerAction.RotateLeft);
        _right.Click += (_, _) => Complete(PdfPageOrganizerAction.RotateRight);
        _half.Click += (_, _) => Complete(PdfPageOrganizerAction.Rotate180);
        _moveBack.Click += (_, _) => MoveSelected(-1);
        _moveForward.Click += (_, _) => MoveSelected(1);
        _leaveOut.Click += (_, _) => LeaveOutSelected();
        _saveOrder.Click += (_, _) => SaveOrder();
        _replace.Click += async (_, _) => await ChooseAndAddAsync(replace: true);
        _insert.Click += async (_, _) => await ChooseAndAddAsync(replace: false);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.A || e.KeyModifiers != KeyModifiers.Meta) return;
            SetSelection(_order);
            e.Handled = true;
        };

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        _status.Margin = new Avalonia.Thickness(12, 4, 12, 10);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        _scroller = new ScrollViewer
        {
            Content = _pages,
            Margin = new Avalonia.Thickness(12),
            Background = Brushes.Transparent, // so that the gaps between the thumbnails take a drop too
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        root.Children.Add(_scroller);
        Content = root;
        DragDrop.SetAllowDrop(_scroller, true);
        DragDrop.AddDragOverHandler(_scroller, OnFileDragOver);
        DragDrop.AddDragLeaveHandler(_scroller, (_, _) => Mark(null, default));
        DragDrop.AddDropHandler(_scroller, async (_, e) => await OnFileDropAsync(e));
        foreach (var page in _order) _thumbs[page] = CreateThumb(page);
        ShowOrder();
        // The program that draws them is compiled again after each update, and until then nothing appears
        _status.Text = Preparing;
        UpdateSelectionLabel();
        Opened += (_, _) => _ = DrawThumbnailsAsync(_path, _password, page => page);
        Closing += OnClosing;
        Closed += (_, _) => Cleanup();
    }

    private const string Preparing = "Preparando las miniaturas… La primera vez después de actualizar Scrinium puede tardar medio minuto.";

    private const string Help = "Clic selecciona una página; ⌘+clic añade o quita; ⇧+clic selecciona un intervalo; ⌘A selecciona todas. " +
                       "Arrastra las miniaturas (o usa las flechas) para cambiar el orden, y suelta aquí un PDF para insertar sus páginas o reemplazar una. El documento original se conservará.";

    private bool OrderChanged => PdfPageOrderPolicy.IsChanged(_order, _pageCount);

    /// <summary>Each thumbnail appears as soon as it is drawn; the window can be used meanwhile.</summary>
    private async Task DrawThumbnailsAsync(string path, string? password, Func<int, int> numberOf)
    {
        try
        {
            await Task.Run(() => _renderer.RenderPdfThumbnailsAsync(path, password, (page, png) =>
            {
                var bitmap = new Bitmap(new MemoryStream(png));
                Dispatcher.UIThread.Post(() =>
                {
                    if (_closing.IsCancellationRequested || !_images.TryGetValue(numberOf(page), out var image)) { bitmap.Dispose(); return; }
                    _bitmaps.Add(bitmap);
                    image.Source = bitmap;
                    if (_status.Text == Preparing) _status.Text = Help;
                });
            }, _closing.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closing.IsCancellationRequested) _status.Text = $"No se pudieron dibujar todas las miniaturas de «{Path.GetFileName(path)}»: {ex.Message}";
        }
    }

    private string NameOf(int page) =>
        _table.IsAdded(page) ? $"{Path.GetFileNameWithoutExtension(_table[page].Source.Path)}, pág. {_table[page].Page}" : $"Página {page}";

    private ToggleButton CreateThumb(int page)
    {
        var name = NameOf(page);
        var image = _images[page] = new Image { Width = 158, Height = 220, Stretch = Stretch.Uniform };
        var mark = _marks[page] = new Border { Padding = new Avalonia.Thickness(MarkWidth), Child = image };
        mark[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SystemControlHighlightAccentBrush");
        var toggle = new ToggleButton
        {
            Width = 184,
            MinHeight = 270,
            Margin = new Avalonia.Thickness(2),
            Padding = new Avalonia.Thickness(8),
            Content = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    mark,
                    new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            },
            Tag = page,
            IsChecked = _selected.Contains(page),
        };
        Avalonia.Automation.AutomationProperties.SetName(toggle, name);
        if (_table.IsAdded(page)) ToolTip.SetTip(toggle, $"Página {_table[page].Page} de «{Path.GetFileName(_table[page].Source.Path)}»");
        var pointerModifiers = KeyModifiers.None;
        toggle.AddHandler(PointerPressedEvent, (_, e) =>
        {
            pointerModifiers = e.KeyModifiers;
            if (!e.GetCurrentPoint(_pages).Properties.IsLeftButtonPressed) return;
            _pressedPage = page;
            _pressedAt = e.GetPosition(_pages);
            _dragging = false;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        toggle.AddHandler(PointerMovedEvent, (_, e) => OnThumbPointerMoved(e), RoutingStrategies.Bubble, handledEventsToo: true);
        toggle.AddHandler(PointerReleasedEvent, (_, e) => OnThumbPointerReleased(e), RoutingStrategies.Bubble, handledEventsToo: true);
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (_settingSelection || _dragging || toggle.Tag is not int number) return; // a drag ends on a release that also toggles: ignored
            var modifiers = pointerModifiers;
            pointerModifiers = KeyModifiers.None;
            var extend = modifiers.HasFlag(KeyModifiers.Shift);
            var next = PdfPageOrderPolicy.ApplyClick(_selected, _selectionAnchor, number, _order,
                toggle: modifiers.HasFlag(KeyModifiers.Meta) || modifiers.HasFlag(KeyModifiers.Control), extend);
            if (!extend) _selectionAnchor = number;
            SetSelection(next);
        };
        return toggle;
    }

    // ---- order: the view can be rearranged (and pages left out) before a new PDF is written with that order ----

    private void ShowOrder()
    {
        _pages.Children.Clear();
        foreach (var page in _order)
            if (_thumbs.TryGetValue(page, out var thumb)) _pages.Children.Add(thumb);
    }

    private void SetOrder(List<int> order, string message)
    {
        _order = order;
        _selected.IntersectWith(_order);
        ShowOrder();
        SetSelection(_selected.ToArray());
        _status.Text = message;
    }

    private void MoveSelected(int delta)
    {
        if (_selected.Count == 0) { _status.Text = "Elige primero una o varias páginas."; return; }
        SetOrder(PdfPageOrderPolicy.MoveBy(_order, _selected, delta), "Orden cambiado: " + SaveHint);
        if (_thumbs.TryGetValue(_order.First(_selected.Contains), out var first)) first.BringIntoView();
    }

    private void LeaveOutSelected()
    {
        if (_selected.Count == 0) { _status.Text = "Elige primero una o varias páginas."; return; }
        if (_selected.Count >= _order.Count) { _status.Text = "No se pueden dejar fuera todas las páginas."; return; }
        var count = _selected.Count;
        var remaining = _order.Where(page => !_selected.Contains(page)).ToList();
        SetOrder(remaining, $"{count} página(s) fuera del resultado; quedan {remaining.Count}. El original no cambia.");
    }

    private void SaveOrder()
    {
        if (!OrderChanged) { _status.Text = "El orden es el del original: no hay nada que guardar."; return; }
        Finish(ArrangeRequest());
    }

    /// <summary>What was asked for when the window closed, or null. The window is not modal, so files can be dragged to it from the main one.</summary>
    public PdfPageOrganizerRequest? Request { get; private set; }

    private PdfPageOrganizerRequest ArrangeRequest() =>
        new(PdfPageOrganizerAction.Arrange, _order.ToArray(), _table.Picks(_order, _password), _order.Any(_table.IsAdded));

    private void Finish(PdfPageOrganizerRequest? request)
    {
        _closeDecided = true;
        Request = request;
        Close();
    }

    // ---- pages of other PDFs: dropped on the middle of a thumbnail they replace it; on its sides, or outside, they go in between ----

    private const double MarkWidth = 3;

    private async Task ChooseAndAddAsync(bool replace)
    {
        if (_busy) return;
        if (replace && _selected.Count == 0) { _status.Text = "Elige primero las páginas que quieres reemplazar."; return; }
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = replace ? "PDF que reemplaza a las páginas seleccionadas" : "PDF que se inserta",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" }, AppleUniformTypeIdentifiers = new[] { "com.adobe.pdf" } } },
        });
        var paths = MacStorageItemPaths.GetLocalPathsAndDispose(files).ToArray();
        if (paths.Length == 0) return;
        var last = _order.FindLastIndex(_selected.Contains);
        await AddPagesAsync(paths, replace ? _selected.ToArray() : Array.Empty<int>(), last < 0 ? _order.Count : last + 1);
    }

    /// <param name="replaced">The pages that go; with none, the new ones are put in at <paramref name="insertAt"/>.</param>
    private async Task AddPagesAsync(IReadOnlyList<string> paths, IReadOnlyList<int> replaced, int insertAt)
    {
        var pdfs = paths.Where(path => File.Exists(path) && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (_busy) return;
        if (pdfs.Length == 0 || pdfs.Length < paths.Count) { _status.Text = "Aquí solo se pueden añadir ficheros PDF."; return; }
        var replacedNames = replaced.Count == 1 ? $"«{NameOf(replaced[0])}» reemplazada" : $"{replaced.Count} páginas reemplazadas";
        SetBusy(true);
        try
        {
            var counts = new List<int>();
            foreach (var pdf in pdfs)
            {
                var info = await Task.Run(() => _inspect(pdf));
                if (info.NeedsPassword) { _status.Text = $"«{Path.GetFileName(pdf)}» está protegido con contraseña: quítasela antes de añadirlo."; return; }
                counts.Add(info.PageCount);
            }
            if (_closing.IsCancellationRequested) return;

            var added = new List<int>();
            for (var i = 0; i < pdfs.Length; i++)
            {
                var numbers = _table.Add(pdfs[i], counts[i]);
                foreach (var number in numbers) _thumbs[number] = CreateThumb(number);
                added.AddRange(numbers);
                _ = DrawThumbnailsAsync(pdfs[i], null, page => numbers[page - 1]);
            }
            var order = _order.ToList();
            if (replaced.Count > 0) order = PdfPageOrderPolicy.Replace(order, replaced, added);
            else order.InsertRange(Math.Clamp(insertAt, 0, order.Count), added);
            SetOrder(order, replaced.Count > 0
                ? $"{replacedNames} por {added.Count} página(s): {SaveHint}"
                : $"{added.Count} página(s) insertadas: {SaveHint}");
            SetSelection(added);
            Dispatcher.UIThread.Post(() => _thumbs[added[0]].BringIntoView(), DispatcherPriority.Background);
        }
        catch (Exception ex) { _status.Text = "No se pudieron añadir las páginas: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private (int? Replace, int InsertAt) DropTarget(DragEventArgs e)
    {
        var point = e.GetPosition(_pages);
        foreach (var page in _order)
        {
            var bounds = _thumbs[page].Bounds;
            if (bounds.Contains(point) && Math.Abs(point.X - bounds.Center.X) < bounds.Width / 4) return (page, 0);
        }
        return (null, InsertPositionAt(point));
    }

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_busy || !e.DataTransfer.Contains(DataFormat.File)) { e.DragEffects = DragDropEffects.None; return; }
        e.DragEffects = DragDropEffects.Copy;
        ScrollNearEdges(e.GetPosition(_scroller).Y);

        var (replace, insertAt) = DropTarget(e);
        if (replace is { } page)
        {
            Mark(page, new Avalonia.Thickness(MarkWidth));
            _status.Text = $"Suelta el PDF para reemplazar «{NameOf(page)}».";
        }
        else if (insertAt < _order.Count)
        {
            Mark(_order[insertAt], new Avalonia.Thickness(MarkWidth, 0, 0, 0));
            _status.Text = $"Suelta el PDF para insertar sus páginas antes de «{NameOf(_order[insertAt])}».";
        }
        else
        {
            Mark(_order[^1], new Avalonia.Thickness(0, 0, MarkWidth, 0));
            _status.Text = "Suelta el PDF para añadir sus páginas al final.";
        }
    }

    private async Task OnFileDropAsync(DragEventArgs e)
    {
        e.Handled = true;
        Mark(null, default);
        if (_busy || !e.DataTransfer.Contains(DataFormat.File)) return;
        var paths = MacStorageItemPaths.GetLocalPathsAndDispose(e.DataTransfer.TryGetFiles()).ToArray();
        var (replace, insertAt) = DropTarget(e);
        e.DragEffects = DragDropEffects.Copy;
        await AddPagesAsync(paths, replace is { } page ? new[] { page } : Array.Empty<int>(), insertAt);
    }

    /// <summary>Shows on a thumbnail where the drop goes: a frame (it is replaced) or a line on one side. The padding gives way, so nothing moves.</summary>
    private void Mark(int? page, Avalonia.Thickness line)
    {
        if (_marked is { } before && before != page && _marks.TryGetValue(before, out var old))
        {
            old.BorderThickness = default;
            old.Padding = new Avalonia.Thickness(MarkWidth);
        }
        _marked = page;
        if (page is not { } now || !_marks.TryGetValue(now, out var mark)) return;
        mark.BorderThickness = line;
        mark.Padding = new Avalonia.Thickness(MarkWidth - line.Left, MarkWidth - line.Top, MarkWidth - line.Right, MarkWidth - line.Bottom);
    }

    // ---- dragging: the dragged pages (the selection, if the pressed page is in it) go before or after the page they are dropped on ----

    private void OnThumbPointerMoved(PointerEventArgs e)
    {
        if (_pressedPage is not int pressed) return; // pressed on a thumbnail and not yet released: the press captured the pointer, so the release comes here too
        var position = e.GetPosition(_pages);
        if (!_dragging)
        {
            if (Math.Abs(position.X - _pressedAt.X) < DragThreshold && Math.Abs(position.Y - _pressedAt.Y) < DragThreshold) return;
            _dragging = true;
            if (!_selected.Contains(pressed)) SetSelection(new[] { pressed });
            foreach (var page in _selected) if (_thumbs.TryGetValue(page, out var thumb)) thumb.Opacity = 0.5;
            _status.Text = "Suelta las páginas donde quieras colocarlas.";
        }

        // Near the top or bottom edge the list scrolls by itself, so far-away positions can be reached
        ScrollNearEdges(e.GetPosition(_scroller).Y);
    }

    private void ScrollNearEdges(double y)
    {
        if (y < 40) _scroller.Offset = _scroller.Offset.WithY(Math.Max(0, _scroller.Offset.Y - 30));
        else if (y > _scroller.Bounds.Height - 40) _scroller.Offset = _scroller.Offset.WithY(_scroller.Offset.Y + 30);
    }

    private void OnThumbPointerReleased(PointerReleasedEventArgs e)
    {
        var wasDragging = _dragging;
        _pressedPage = null;
        if (!wasDragging) return;
        foreach (var thumb in _thumbs.Values) thumb.Opacity = 1;
        var insertAt = InsertPositionAt(e.GetPosition(_pages));
        SetOrder(PdfPageOrderPolicy.MoveTo(_order, _selected, insertAt), "Orden cambiado: " + SaveHint);
        _dragging = false;
    }

    /// <summary>Where a drop at <paramref name="point"/> goes: before a page when on its left half (or above its row), after it on its right half; after the last page otherwise.</summary>
    private int InsertPositionAt(Avalonia.Point point)
    {
        for (var index = 0; index < _order.Count; index++)
        {
            if (!_thumbs.TryGetValue(_order[index], out var thumb)) continue;
            var bounds = thumb.Bounds;
            if (point.Y < bounds.Top) return index;
            if (point.Y <= bounds.Bottom && point.X < bounds.Right)
                return point.X > bounds.Center.X ? index + 1 : index;
        }
        return _order.Count;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeDecided || !OrderChanged) return;
        e.Cancel = true; // decided below; Close is issued again once the answer is known
        var answer = await new UnsavedOrderDialog().ShowDialog<bool?>(this);
        if (answer is null) return;
        Finish(answer == true ? ArrangeRequest() : null);
    }

    private void SetSelection(IEnumerable<int> pages)
    {
        _settingSelection = true;
        try
        {
            _selected.Clear();
            _selected.UnionWith(pages.Where(_order.Contains));
            foreach (var (page, toggle) in _thumbs)
                toggle.IsChecked = _selected.Contains(page);
        }
        finally { _settingSelection = false; }
        UpdateSelectionLabel();
    }

    private void UpdateSelectionLabel()
    {
        _selectionLabel.Text = $"{_selected.Count} de {_order.Count} seleccionadas";
        SetActionState();
    }

    private void SetActionState()
    {
        var enabled = !_busy && _selected.Count > 0;
        _extract.IsEnabled = _left.IsEnabled = _right.IsEnabled = _half.IsEnabled = enabled;
        _moveBack.IsEnabled = _moveForward.IsEnabled = _leaveOut.IsEnabled = _replace.IsEnabled = enabled;
        _saveOrder.IsEnabled = _insert.IsEnabled = !_busy;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SetActionState();
    }

    private void Complete(PdfPageOrganizerAction action)
    {
        if (_selected.Count == 0) return;
        // These work on the original's pages and close the window: what was changed in the view would be lost
        if (OrderChanged) { _status.Text = "Has cambiado las páginas: guarda antes el PDF nuevo, o cierra la ventana sin guardar, para girar o extraer."; return; }
        Finish(new PdfPageOrganizerRequest(action, _selected.Order().ToArray()));
    }

    private void Cleanup()
    {
        _closing.Cancel();
        Content = null;
        foreach (var bitmap in _bitmaps) bitmap.Dispose();
        _bitmaps.Clear();
    }

    /// <summary>«Guardar», «No guardar» or «Cancelar» when closing with a changed order: true, false or null.</summary>
    private sealed class UnsavedOrderDialog : Window
    {
        public UnsavedOrderDialog()
        {
            Title = "Organizar páginas";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var panel = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(20) };
            panel.Children.Add(new TextBlock
            {
                Text = "Has cambiado las páginas o su orden y no lo has guardado.\n\n¿Guardar el PDF nuevo antes de cerrar?",
                TextWrapping = TextWrapping.Wrap,
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
            var discard = new Button { Content = "No guardar" };
            var cancel = new Button { Content = "Cancelar" };
            var save = new Button { Content = "Guardar" };
            discard.Click += (_, _) => Close(false);
            cancel.Click += (_, _) => Close(null);
            save.Click += (_, _) => Close(true);
            buttons.Children.Add(discard);
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            panel.Children.Add(buttons);
            Content = panel;
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Close(null); }
                else if (e.Key == Key.Enter) { e.Handled = true; Close(true); }
            };
        }
    }
}
