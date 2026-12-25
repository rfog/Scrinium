using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Security.Cryptography;
using Scrinium.Search.Extraction;
using Scrinium.Search;

namespace Anaquel.Mac;

internal sealed class PdfPreviewWindow : Window
{
    private readonly string _path;
    private readonly MacVisionOcrProvider _renderer;
    private readonly int _pageCount;
    private readonly string _inboxDirectory;
    private readonly MacPdfAnnotationSettings _annotationSettings;
    private readonly Func<string, Task>? _onSourceChanged;
    private string? _password;
    private readonly Image _image = new()
    {
        Stretch = Avalonia.Media.Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly TextBlock _pageLabel = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 90, TextAlignment = Avalonia.Media.TextAlignment.Center };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _previous = new() { Content = "Página anterior" };
    private readonly Button _next = new() { Content = "Página siguiente" };
    private readonly Button _searchOcr = new() { Content = "Buscar con OCR" };
    private readonly ComboBox _resolution = new() { Width = 150 };
    private readonly TextBox _search = new() { PlaceholderText = "Buscar en el PDF…", MinWidth = 160 };
    private readonly TextBlock _matchLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _previousMatch = new() { Content = "Coincidencia anterior", IsEnabled = false };
    private readonly Button _nextMatch = new() { Content = "Coincidencia siguiente", IsEnabled = false };
    private readonly Button _saveHighlight = new() { Content = "Guardar marcas…" };
    private readonly ComboBox _markKind = new() { Width = 120, SelectedIndex = 0 };
    private readonly Button _addNote = new() { Content = "Añadir nota a página…" };
    private readonly Button _draw = new() { Content = "Dibujar" };
    private readonly Button _undoStroke = new() { Content = "Deshacer trazo", IsEnabled = false };
    private readonly Button _saveInk = new() { Content = "Guardar dibujo…", IsEnabled = false };
    private readonly Canvas _inkCanvas = new() { Background = Avalonia.Media.Brushes.Transparent, IsHitTestVisible = false };
    private readonly Grid _pageSurface = new();
    private readonly List<List<Avalonia.Point>> _strokes = new();
    private readonly CancellationTokenSource _previewLifetime = new();
    private List<Avalonia.Point>? _activeStroke;
    private bool _drawing;
    private IReadOnlyList<int> _matches = Array.Empty<int>();
    private string? _matchedQuery;
    private int _matchIndex = -1;
    private Bitmap? _currentBitmap;
    private int _page = 1;

    /// <summary>The page shown when the window closed: where the reading stopped.</summary>
    public int CurrentPage => _page;
    private int _maxDimension = 1600;
    private bool _loading;

    public PdfPreviewWindow(string path, int pageCount, MacVisionOcrProvider renderer, string inboxDirectory, string? password = null,
        MacPdfAnnotationSettings? annotationSettings = null, Func<string, Task>? onSourceChanged = null,
        string? initialSearchQuery = null, int initialPage = 1)
    {
        _page = Math.Clamp(initialPage, 1, Math.Max(1, pageCount));
        _path = path;
        _pageCount = pageCount;
        _renderer = renderer;
        _inboxDirectory = inboxDirectory;
        _annotationSettings = annotationSettings?.Copy() ?? new MacPdfAnnotationSettings();
        _onSourceChanged = onSourceChanged;
        _password = password;
        _search.Text = initialSearchQuery?.Trim() ?? string.Empty;
        _saveHighlight.IsEnabled = string.IsNullOrEmpty(password);
        _addNote.IsEnabled = string.IsNullOrEmpty(password);
        _draw.IsEnabled = _undoStroke.IsEnabled = _saveInk.IsEnabled = string.IsNullOrEmpty(password);
        Title = "Vista PDF — " + Path.GetFileName(path);
        Width = 1050;
        Height = 820;
        MinWidth = 700;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _resolution.Items.Add("Rápida · 1000 px");
        _resolution.Items.Add("Normal · 1600 px");
        _resolution.Items.Add("Alta · 2400 px");
        _resolution.Items.Add("Máxima · 3200 px");
        _resolution.SelectedIndex = 1;
        ToolTip.SetTip(_resolution, "Resolución de la página en pantalla");
        _resolution.SelectionChanged += async (_, _) =>
        {
            _maxDimension = _resolution.SelectedIndex switch { 0 => 1000, 2 => 2400, 3 => 3200, _ => 1600 };
            await LoadPageAsync(_page, force: true);
        };
        _previous.Click += async (_, _) => await LoadPageAsync(_page - 1);
        _next.Click += async (_, _) => await LoadPageAsync(_page + 1);
        _search.KeyDown += async (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) await SearchAsync(); };
        _searchOcr.Click += async (_, _) => await SearchWithOcrAsync();
        _previousMatch.Click += async (_, _) => await StepMatchAsync(-1);
        _nextMatch.Click += async (_, _) => await StepMatchAsync(1);
        _markKind.ItemsSource = new[] { "Resaltar", "Subrayar", "Tachar" };
        _markKind.SelectedIndex = 0;
        ToolTip.SetTip(_markKind, "Cómo se marca la frase buscada al guardar: resaltado, subrayado o tachado (anotaciones reales que ven todos los visores)");
        _saveHighlight.Click += async (_, _) => await SaveHighlightsAsync();
        _addNote.Click += async (_, _) => await AddNoteAsync();
        _draw.Click += (_, _) => SetDrawing(!_drawing);
        _undoStroke.Click += (_, _) => UndoStroke();
        _saveInk.Click += async (_, _) => await SaveInkAsync();
        _inkCanvas.PointerPressed += InkPointerPressed;
        _inkCanvas.PointerMoved += InkPointerMoved;
        _inkCanvas.PointerReleased += InkPointerReleased;

        var find = new Button { Content = "Buscar" };
        find.Click += async (_, _) => await SearchAsync();
        ToolTip.SetTip(_searchOcr, "Reconocer el texto de las páginas escaneadas y buscar en él");
        ToolTip.SetTip(_saveHighlight, "Guardar en el PDF las coincidencias marcadas como resaltado, subrayado o tachado");
        MacIcons.Iconize(_previous, "ChevronLeft");
        MacIcons.Iconize(_next, "ChevronRight");
        MacIcons.Iconize(find, "Magnify");
        MacIcons.Iconize(_searchOcr, "TextSearch");
        MacIcons.Iconize(_previousMatch, "ChevronUp");
        MacIcons.Iconize(_nextMatch, "ChevronDown");
        MacIcons.Iconize(_saveHighlight, "Marker");
        MacIcons.Iconize(_addNote, "NotePlusOutline");
        MacIcons.Iconize(_draw, "Draw", label => label.StartsWith("Terminar", StringComparison.Ordinal) ? "Check" : null);
        MacIcons.Iconize(_undoStroke, "Undo");
        MacIcons.Iconize(_saveInk, "ContentSaveOutline");
        _search.Margin = new Avalonia.Thickness(0, 0, 2, 0);
        var toolbar = MacIcons.Bar(
            _previous, _pageLabel, _next, MacIcons.Separator(),
            _resolution, MacIcons.Separator(),
            _search, find, _searchOcr, _previousMatch, _matchLabel, _nextMatch, MacIcons.Separator(),
            _markKind, _saveHighlight, _addNote, MacIcons.Separator(), _draw, _undoStroke, _saveInk);
        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new Avalonia.Thickness(12, 4, 12, 10);
        root.Children.Add(_status);
        _pageSurface.Children.Add(_image);
        _pageSurface.Children.Add(_inkCanvas);
        root.Children.Add(new ScrollViewer
        {
            Content = _pageSurface,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Margin = new Avalonia.Thickness(12, 8, 12, 0),
        });
        Content = root;
        Opened += async (_, _) =>
        {
            await LoadPageAsync(_page, force: true);
            if (!string.IsNullOrWhiteSpace(_search.Text)) await SearchAsync();
        };
        Closed += (_, _) => { _previewLifetime.Cancel(); _image.Source = null; _currentBitmap?.Dispose(); _currentBitmap = null; _password = null; };
        UpdateNavigation();
    }

    private void SetDrawing(bool enabled)
    {
        _drawing = enabled;
        _inkCanvas.IsHitTestVisible = enabled;
        _draw.Content = enabled ? "Terminar dibujo" : "Dibujar";
        _status.Text = enabled ? "Dibujo activo: arrastra sobre la página. Cada trazo se guardará como anotación PDF." : "Dibujo desactivado.";
    }

    private void InkPointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (!_drawing || _inkCanvas.Width <= 0 || _inkCanvas.Height <= 0) return;
        _activeStroke = new List<Avalonia.Point>();
        _strokes.Add(_activeStroke);
        _activeStroke.Add(e.GetPosition(_inkCanvas));
        e.Pointer.Capture(_inkCanvas);
        AddStrokeVisual(_activeStroke);
        UpdateInkButtons();
    }

    private void InkPointerMoved(object? sender, Avalonia.Input.PointerEventArgs e)
    {
        if (_activeStroke is null || e.Pointer.Captured != _inkCanvas) return;
        var point = e.GetPosition(_inkCanvas);
        if (_activeStroke.Count > 0 && Math.Sqrt(Math.Pow(_activeStroke[^1].X - point.X, 2) + Math.Pow(_activeStroke[^1].Y - point.Y, 2)) < 1.5) return;
        _activeStroke.Add(point);
        RefreshStrokeVisual(_activeStroke);
    }

    private void InkPointerReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (_activeStroke is null) return;
        e.Pointer.Capture(null);
        _activeStroke = null;
        UpdateInkButtons();
    }

    private void AddStrokeVisual(List<Avalonia.Point> points)
    {
        var visual = new Avalonia.Controls.Shapes.Polyline { Stroke = new Avalonia.Media.SolidColorBrush(InkColor()), StrokeThickness = Math.Max(2, _annotationSettings.InkThickness), StrokeLineCap = Avalonia.Media.PenLineCap.Round, StrokeJoin = Avalonia.Media.PenLineJoin.Round, Tag = points };
        _inkCanvas.Children.Add(visual);
        RefreshStrokeVisual(points);
    }

    private void RefreshStrokeVisual(List<Avalonia.Point> points)
    {
        var visual = _inkCanvas.Children.OfType<Avalonia.Controls.Shapes.Polyline>().LastOrDefault(shape => ReferenceEquals(shape.Tag, points));
        if (visual is not null) visual.Points = new Avalonia.Collections.AvaloniaList<Avalonia.Point>(points);
    }

    private Avalonia.Media.Color InkColor() => _annotationSettings.InkColor.ToLowerInvariant() switch
    {
        "blue" => Avalonia.Media.Colors.DodgerBlue,
        "green" => Avalonia.Media.Colors.ForestGreen,
        "black" => Avalonia.Media.Colors.Black,
        _ => Avalonia.Media.Colors.Red,
    };

    private void UndoStroke()
    {
        if (_strokes.Count == 0) return;
        var last = _strokes[^1];
        _strokes.RemoveAt(_strokes.Count - 1);
        var visual = _inkCanvas.Children.OfType<Avalonia.Controls.Shapes.Polyline>().FirstOrDefault(shape => ReferenceEquals(shape.Tag, last));
        if (visual is not null) _inkCanvas.Children.Remove(visual);
        UpdateInkButtons();
    }

    private void UpdateInkButtons()
    {
        _undoStroke.IsEnabled = string.IsNullOrEmpty(_password) && _strokes.Count > 0;
        _saveInk.IsEnabled = string.IsNullOrEmpty(_password) && _strokes.Count > 0;
    }

    private async Task SaveInkAsync()
    {
        if (!string.IsNullOrEmpty(_password)) { _status.Text = "Las anotaciones están desactivadas para conservar la protección del PDF."; return; }
        if (_strokes.Count == 0 || _inkCanvas.Width <= 0 || _inkCanvas.Height <= 0) return;
        var normalized = _strokes.Where(stroke => stroke.Count >= 2).Select(stroke =>
            (IReadOnlyList<(double X, double Y)>)stroke.Select(point =>
                (Math.Clamp(point.X / _inkCanvas.Width, 0, 1), Math.Clamp(point.Y / _inkCanvas.Height, 0, 1))).ToArray()).ToArray();
        if (normalized.Length == 0) { _status.Text = "Dibuja un trazo de al menos dos puntos."; return; }
        var destination = await SelectAnnotationDestinationAsync();
        if (destination is null) return;
        _saveInk.IsEnabled = false;
        string? output = null;
        try
        {
            var (target, expectedHash) = await CreateAnnotationOutputAsync("dibujo", destination.Value);
            output = target;
            var count = await Task.Run(() => _renderer.CreatePdfInk(_path, _page, normalized, output, _annotationSettings.InkColor, _annotationSettings.InkThickness));
            if (destination == PdfAnnotationDestination.ReplaceOriginal)
            {
                PreservePdfMode(output);
                _status.Text = "Aplicando el dibujo al PDF original…";
                await ReplaceOriginalAsync(output, expectedHash!);
                output = null;
                _strokes.Clear();
                _inkCanvas.Children.Clear();
                UpdateInkButtons();
                if (_onSourceChanged is not null) await _onSourceChanged(_path);
                await LoadPageAsync(_page, force: true);
                _status.Text = $"Guardados {count} trazo(s) en el PDF original.";
            }
            else
            {
                _status.Text = $"Guardada una copia con {count} trazo(s): {Path.GetFileName(output)}. El original no se modificó.";
                output = null;
            }
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar el dibujo: " + ex.Message; }
        finally { if (output is not null) TryDelete(output); UpdateInkButtons(); }
    }

    private async Task SaveHighlightsAsync()
    {
        if (!string.IsNullOrEmpty(_password)) { _status.Text = "Las anotaciones están desactivadas para conservar la protección del PDF."; return; }
        var query = _search.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query)) { _status.Text = "Escribe una frase en Buscar antes de guardar las marcas."; return; }
        // The same colours as Anaquel for Windows uses for its underline and strike-out marks
        var (kind, color, label, suffix) = _markKind.SelectedIndex switch
        {
            1 => ("underline", "#1E66D0", "subrayado(s)", "subrayado"),
            2 => ("strikeOut", "#D92B2B", "tachado(s)", "tachado"),
            _ => ("highlight", MacPdfHighlightPalette.ResolveHex(_annotationSettings.HighlightColor, _annotationSettings.HighlightColors), "resaltado(s)", "resaltado"),
        };
        var destination = await SelectAnnotationDestinationAsync();
        if (destination is null) return;
        _saveHighlight.IsEnabled = false;
        string? output = null;
        try
        {
            var (target, expectedHash) = await CreateAnnotationOutputAsync(suffix, destination.Value);
            output = target;
            var count = await Task.Run(() => _renderer.CreateHighlightedPdf(_path, query, output, color, kind));
            if (destination == PdfAnnotationDestination.ReplaceOriginal)
            {
                PreservePdfMode(output);
                _status.Text = "Aplicando los resaltados al PDF original…";
                await ReplaceOriginalAsync(output, expectedHash!);
                output = null;
                if (_onSourceChanged is not null) await _onSourceChanged(_path);
                await LoadPageAsync(_page, force: true);
                _status.Text = $"Guardados {count} {label} en el PDF original.";
            }
            else
            {
                _status.Text = $"Guardada una copia con {count} {label} en Inbox: {Path.GetFileName(output)}. El original no se modificó.";
                output = null;
            }
        }
        catch (Exception ex) { _status.Text = "No se pudieron guardar los resaltados: " + ex.Message; }
        finally { if (output is not null) TryDelete(output); _saveHighlight.IsEnabled = true; }
    }

    private async Task AddNoteAsync()
    {
        if (!string.IsNullOrEmpty(_password)) { _status.Text = "Las anotaciones están desactivadas para conservar la protección del PDF."; return; }
        var note = await new InboxNoteDialog("Nota PDF", "", isNew: true).ShowDialog<InboxNote?>(this);
        if (note is null) return;
        var content = string.IsNullOrWhiteSpace(note.Content) ? note.Title : note.Title + "\n" + note.Content;
        var destination = await SelectAnnotationDestinationAsync();
        if (destination is null) return;
        _addNote.IsEnabled = false;
        string? output = null;
        try
        {
            var (target, expectedHash) = await CreateAnnotationOutputAsync($"nota pág. {_page}", destination.Value);
            output = target;
            await Task.Run(() => _renderer.CreatePdfNote(_path, _page, content, output,
                _annotationSettings.NoteTextColor, _annotationSettings.NoteFontSize));
            if (destination == PdfAnnotationDestination.ReplaceOriginal)
            {
                PreservePdfMode(output);
                _status.Text = "Aplicando la nota al PDF original…";
                await ReplaceOriginalAsync(output, expectedHash!);
                output = null;
                if (_onSourceChanged is not null) await _onSourceChanged(_path);
                await LoadPageAsync(_page, force: true);
                _status.Text = $"Guardada la nota en la página {_page} del PDF original.";
            }
            else
            {
                _status.Text = $"Guardada una copia con nota en la página {_page}: {Path.GetFileName(output)}. El original no se modificó.";
                output = null;
            }
        }
        catch (Exception ex) { _status.Text = "No se pudo añadir la nota: " + ex.Message; }
        finally { if (output is not null) TryDelete(output); _addNote.IsEnabled = true; }
    }

    private Task<PdfAnnotationDestination?> SelectAnnotationDestinationAsync() =>
        new PdfAnnotationDestinationDialog(_path).ShowDialog<PdfAnnotationDestination?>(this);

    private async Task<(string OutputPath, string? ExpectedHash)> CreateAnnotationOutputAsync(string suffix, PdfAnnotationDestination destination)
    {
        if (destination == PdfAnnotationDestination.InboxCopy)
        {
            var stem = FileNames.Sanitize(Path.GetFileNameWithoutExtension(_path) + " - " + suffix);
            var output = Path.Combine(_inboxDirectory, stem + Path.GetExtension(_path));
            for (var number = 2; File.Exists(output) || Directory.Exists(output); number++)
                output = Path.Combine(_inboxDirectory, $"{stem} ({number}){Path.GetExtension(_path)}");
            return (output, null);
        }

        if (!File.Exists(_path) || (File.GetAttributes(_path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("No se reemplazan PDFs inexistentes ni enlaces simbólicos.");
        if (_renderer.CanReadSource is not null && !_renderer.CanReadSource(_path))
            throw new UnauthorizedAccessException("No se ha autorizado la lectura de este PDF remoto.");
        var expectedHash = await Task.Run(() =>
        {
            using var stream = File.OpenRead(_path);
            return Convert.ToHexString(SHA256.HashData(stream));
        });
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_path))!, "." + Path.GetFileName(_path) + ".anaquel-" + Guid.NewGuid().ToString("N") + ".tmp");
        return (temporary, expectedHash);
    }

    private async Task ReplaceOriginalAsync(string replacementPath, string expectedHash)
    {
        if (_renderer.CanReadSource is not null && !_renderer.CanReadSource(_path))
            throw new UnauthorizedAccessException("Se retiró el permiso de lectura del PDF remoto; no se reemplazó.");
        await Task.Run(() => MacSharedFileAccess.ReplaceFileIfUnchanged(_path, replacementPath, expectedHash));
    }

    private void PreservePdfMode(string replacementPath)
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            File.SetUnixFileMode(replacementPath, File.GetUnixFileMode(_path));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task SearchAsync()
    {
        var query = _search.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query)) { _matches = Array.Empty<int>(); _matchedQuery = null; UpdateMatches("Escribe un texto para buscar."); return; }
        _search.IsEnabled = false;
        _matchedQuery = null;
        _status.Text = "Buscando en la capa de texto del PDF…";
        try
        {
            _matches = string.IsNullOrEmpty(_password)
                ? await Task.Run(() => PdfTextExtractor.FindPages(_path, query))
                : await Task.Run(() => _renderer.FindPdfPages(_path, query, _password));
            if (_matches.Count == 0)
            {
                _matchIndex = -1;
                UpdateMatches("Sin coincidencias en texto; las páginas escaneadas necesitan OCR.");
                return;
            }
            _matchIndex = 0;
            _matchedQuery = query;
            UpdateMatches(null);
            await LoadPageAsync(_matches[0], force: true);
            _status.Text = $"Búsqueda completada: coincidencias en {_matches.Count} página(s).";
        }
        catch (Exception ex) { _matches = Array.Empty<int>(); _matchIndex = -1; _matchedQuery = null; UpdateMatches("Error al buscar: " + ex.Message); }
        finally { _search.IsEnabled = true; }
    }

    private async Task SearchWithOcrAsync()
    {
        var query = _search.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query)) { _matches = Array.Empty<int>(); _matchedQuery = null; UpdateMatches("Escribe un texto para buscar con OCR."); return; }
        _searchOcr.IsEnabled = false;
        _search.IsEnabled = false;
        _matchedQuery = null;
        _status.Text = "Reconociendo las páginas con Vision para buscar en el PDF escaneado…";
        try
        {
            var document = await Task.Run(() => _renderer.RecognizeDetailedNow(_path, _password, _previewLifetime.Token), _previewLifetime.Token);
            if (_previewLifetime.IsCancellationRequested) return;
            _matches = document.Pages.Select((page, index) => (page, index))
                .Where(item => item.page.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.index + 1).ToArray();
            if (_matches.Count == 0)
            {
                _matchIndex = -1;
                UpdateMatches("OCR terminado: no se encontró esa frase.");
                return;
            }
            _matchIndex = 0;
            _matchedQuery = query;
            UpdateMatches(null);
            await LoadPageAsync(_matches[0], force: true);
            if (!_previewLifetime.IsCancellationRequested)
                _status.Text = $"OCR completado: coincidencias en {_matches.Count} página(s).";
        }
        catch (OperationCanceledException) when (_previewLifetime.IsCancellationRequested) { }
        catch (Exception ex) { _matches = Array.Empty<int>(); _matchIndex = -1; _matchedQuery = null; UpdateMatches("No se pudo buscar con OCR: " + ex.Message); }
        finally { _searchOcr.IsEnabled = true; _search.IsEnabled = true; }
    }

    private async Task StepMatchAsync(int delta)
    {
        if (_matches.Count == 0) return;
        _matchIndex = (_matchIndex + delta + _matches.Count) % _matches.Count;
        UpdateMatches(null);
        await LoadPageAsync(_matches[_matchIndex]);
    }

    private void UpdateMatches(string? status)
    {
        _previousMatch.IsEnabled = _matches.Count > 0 && !_loading;
        _nextMatch.IsEnabled = _matches.Count > 0 && !_loading;
        _matchLabel.Text = _matches.Count == 0 ? "" : $"{_matchIndex + 1} de {_matches.Count} páginas";
        if (status is not null) _status.Text = status;
    }

    private async Task LoadPageAsync(int page, bool force = false)
    {
        if (_previewLifetime.IsCancellationRequested || !IsVisible || _loading || page < 1 || page > _pageCount) return;
        if (!force && page == _page && _currentBitmap is not null) return;
        _loading = true;
        UpdateNavigation();
        _status.Text = $"Representando página {page}…";
        string? temporaryImagePath = null;
        try
        {
            var query = _matches.Contains(page) ? _matchedQuery : null;
            var imagePath = await Task.Run(() => _renderer.RenderPdfPage(_path, page, _maxDimension, _password,
                _previewLifetime.Token, query), _previewLifetime.Token);
            if (!string.IsNullOrEmpty(_password)) temporaryImagePath = imagePath;
            if (!IsVisible) return;
            var bitmap = new Bitmap(imagePath);
            if (temporaryImagePath is not null)
            {
                try { File.Delete(temporaryImagePath); } catch (IOException) { }
                temporaryImagePath = null;
            }
            var previous = _currentBitmap;
            _currentBitmap = bitmap;
            _image.Source = bitmap;
            var renderScale = Math.Max(1, RenderScaling);
            _image.Width = bitmap.PixelSize.Width / renderScale;
            _image.Height = bitmap.PixelSize.Height / renderScale;
            _inkCanvas.Width = _image.Width;
            _inkCanvas.Height = _image.Height;
            _strokes.Clear();
            _inkCanvas.Children.Clear();
            UpdateInkButtons();
            _page = page;
            previous?.Dispose();
            _status.Text = string.IsNullOrEmpty(_password)
                ? "Solo lectura · el PDF original no se modifica."
                : "PDF protegido · contraseña temporal y vista previa eliminada tras cargarla; anotaciones desactivadas para conservar el cifrado.";
            UpdateNavigation();
        }
        catch (OperationCanceledException) when (_previewLifetime.IsCancellationRequested)
        {
            _status.Text = "Vista previa cancelada al cerrar la ventana.";
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo mostrar la página: " + ex.Message;
        }
        finally
        {
            if (temporaryImagePath is not null)
            {
                try { File.Delete(temporaryImagePath); } catch (IOException) { }
            }
            _loading = false;
            UpdateNavigation();
        }
    }

    private void UpdateNavigation()
    {
        _pageLabel.Text = $"Página {_page} de {_pageCount}";
        _previous.IsEnabled = !_loading && _page > 1;
        _next.IsEnabled = !_loading && _page < _pageCount;
        _resolution.IsEnabled = !_loading;
        _previousMatch.IsEnabled = !_loading && _matches.Count > 0;
        _nextMatch.IsEnabled = !_loading && _matches.Count > 0;
    }
}
