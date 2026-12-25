using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Collections;
using System.Collections.ObjectModel;
using System.Security;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Feeds;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private Control CreateItemView(object? item)
    {
        if (item is FeedListItem feedItem)
        {
            return new TextBlock
            {
                Text = $"{(feedItem.IsRead ? "✓" : "●")} {feedItem.Entry.Title}\n{feedItem.Entry.Published?.ToLocalTime().ToString("g") ?? "Sin fecha"}",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Margin = new Avalonia.Thickness(6),
            };
        }

        if (item is SearchHit hit)
        {
            var snippet = hit.Snippet.Replace(SearchHit.HighlightStart, ' ').Replace(SearchHit.HighlightEnd, ' ');
            return new TextBlock
            {
                Text = $"{(File.Exists(hit.FullPath) ? "" : "No disponible · ")}{hit.FileName}\n{hit.RelativePath}\n{snippet}",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Margin = new Avalonia.Thickness(6),
            };
        }

        if (item is DevonthinkItem record) return CreateDevonthinkRow(record);

        if (item is FileEntry entry)
        {
            var view = _config.ViewMode == "icons" ? CreateFileTile(entry) : CreateFileListRow(entry);
            return view;
        }

        return new TextBlock { Text = item?.ToString() ?? "", Margin = new Avalonia.Thickness(6) };
    }

    private Control CreateFileTile(FileEntry entry)
    {
        var label = new TextBlock
        {
            Text = entry.Name,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            MaxHeight = 38,
        };
        ToolTip.SetTip(label, entry.Name + (entry.IsDirectory ? "" : "\n" + entry.Details));
        // One box for the icon and the thumbnail, so the names line up whether a file has a picture or not
        var slot = new Grid { Width = 110, Height = 62, HorizontalAlignment = HorizontalAlignment.Center, Children = { CreateFileKindIcon(entry.IsDirectory, entry.Type, 44) } };
        var content = new StackPanel
        {
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { slot, label },
        };
        if (!entry.IsDirectory && _config.Thumbnails && ThumbnailFormat.Handles(entry.FullPath)) AttachThumbnail(slot, entry.FullPath, framed: true);
        return new Border
        {
            Width = 132,
            Height = 108,
            Margin = new Avalonia.Thickness(4),
            Padding = new Avalonia.Thickness(6),
            CornerRadius = new Avalonia.CornerRadius(8),
            BorderThickness = new Avalonia.Thickness(1),
            BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(48, 128, 128, 128)),
            Child = content,
        };
    }

    /// <summary>
    /// The first page, the cover or the picture takes the place of the icon in its <paramref name="slot"/> once it is in view (the icon tiles are not
    /// virtualized, so a folder of thousands of PDF must not ask for all of them at once); in the list, tiny. One at a time, through the index
    /// catalog: the stored one, or made now and kept.
    /// </summary>
    private void AttachThumbnail(Panel slot, string path, bool framed)
    {
        var content = slot;
        var asked = false;
        void OnViewport(object? sender, Avalonia.Layout.EffectiveViewportChangedEventArgs e)
        {
            if (asked || e.EffectiveViewport.Width <= 0) return;
            var near = e.EffectiveViewport.Inflate(new Avalonia.Thickness(0, e.EffectiveViewport.Height));
            if (!near.Intersects(new Avalonia.Rect(content.Bounds.Size))) return;
            asked = true;
            content.EffectiveViewportChanged -= OnViewport;
            _ = LoadThumbnailAsync(slot, path, framed);
        }
        content.EffectiveViewportChanged += OnViewport;
    }

    private static readonly SemaphoreSlim ThumbnailGate = new(1, 1);

    private async Task LoadThumbnailAsync(Panel slot, string path, bool framed)
    {
        byte[]? bytes;
        await ThumbnailGate.WaitAsync();
        try { bytes = await Catalog.GetThumbnailAsync(path, true, CancellationToken.None); }
        catch (Exception ex) { MacAppLog.Warn("Miniatura de " + Path.GetFileName(path) + ": " + ex.Message); return; }
        finally { ThumbnailGate.Release(); }
        if (bytes is null || bytes.Length == 0) return;
        Avalonia.Media.Imaging.Bitmap bitmap;
        try { bitmap = await Task.Run(() => Avalonia.Media.Imaging.Bitmap.DecodeToHeight(new MemoryStream(bytes), 124)); }
        catch (Exception ex) { MacAppLog.Warn("Miniatura de " + Path.GetFileName(path) + ": " + ex.Message); return; }
        // In place of the icon, filling its box (the tile and the row keep their size); in a tile, with a thin edge so a white page stands out
        var image = new Image { Source = bitmap, MaxHeight = slot.Height, MaxWidth = slot.Width, Stretch = Avalonia.Media.Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        slot.Children.Clear();
        slot.Children.Add(framed
            ? new Border
            {
                BorderThickness = new Avalonia.Thickness(1),
                BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(64, 128, 128, 128)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = image,
            }
            : image);
    }

    private void ApplyFileViewMode()
    {
        _fileListHeaderScroll.IsVisible = _items.ItemsSource is IEnumerable<FileEntry> && _config.ViewMode != "icons";
        var icons = _config.ViewMode == "icons";
        // The columns scroll sideways; the tiles must wrap at the width of the pane instead
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, ShouldUseIconView(_items.ItemsSource, _config.ViewMode)
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _iconsModeButton.Opacity = icons ? 1 : 0.45; // the one in use stands out
        _listModeButton.Opacity = icons ? 0.45 : 1;
        _items.ItemsPanel = new FuncTemplate<Panel?>(() => CreateFileItemsPanel(
            ShouldUseIconView(_items.ItemsSource, _config.ViewMode)));
    }

    private void AttachFileListScrollSync()
    {
        var candidate = _items.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (candidate is null || ReferenceEquals(candidate, _itemsScrollViewer)) return;
        if (_itemsScrollViewer is not null) _itemsScrollViewer.ScrollChanged -= OnFileListScrollChanged;
        _itemsScrollViewer = candidate;
        _itemsScrollViewer.ScrollChanged += OnFileListScrollChanged;
        _fileListHeaderScroll.Offset = new Avalonia.Vector(_itemsScrollViewer.Offset.X, 0);
    }

    private void OnFileListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_itemsScrollViewer is null) return;
        _fileListHeaderScroll.Offset = new Avalonia.Vector(_itemsScrollViewer.Offset.X, 0);
    }

    /// <summary>A row of the file list, told apart by its type (see <see cref="ConstrainFileListRowWidths"/>).</summary>
    private sealed class FileListRow : Grid;

    private Control CreateFileListRow(FileEntry entry)
    {
        var grid = new FileListRow
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Avalonia.Thickness(6, 2),
        };
        AddFileListColumns(grid, header: false);
        // A horizontal StackPanel measures its children with infinite width, so
        // TextTrimming never activates and long names paint over the next column.
        // Grid's star-sized text column gives the label the actual remaining width.
        var name = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            ColumnSpacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var iconSlot = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Children = { CreateFileKindIcon(entry.IsDirectory, entry.Type, 16) } };
        name.Children.Add(iconSlot);
        if (!entry.IsDirectory && _config.Thumbnails && ThumbnailFormat.Handles(entry.FullPath)) AttachThumbnail(iconSlot, entry.FullPath, framed: false);
        var nameLabel = new TextBlock
        {
            Text = entry.Name,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        name.Children.Add(nameLabel);
        Grid.SetColumn(nameLabel, 1);
        grid.Children.Add(name);
        Grid.SetColumn(name, 0);
        AddFileListCell(grid, entry.ModifiedText, 2, Avalonia.Media.TextAlignment.Left);
        AddFileListCell(grid, FileTypeColumnLabel(entry), 4, Avalonia.Media.TextAlignment.Left);
        AddFileListCell(grid, entry.SizeText, 6, Avalonia.Media.TextAlignment.Right);
        ToolTip.SetTip(grid, entry.Name + "\n" + FileTypeLabel(entry) +
            (entry.IsDirectory ? "" : "\n" + entry.Details));
        return grid;
    }

    /// <summary>The icon of the kind of file, in its colour, as in Anaquel for Windows.</summary>
    private static Control CreateFileKindIcon(bool isDirectory, string extension, double size)
    {
        var kind = MacFileKinds.Of(isDirectory, extension);
        return new PathIcon
        {
            Data = MacFileKinds.GeometryOf(kind),
            Foreground = MacFileKinds.BrushOf(kind),
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }

    /// <summary>The widths of the visible rows follow the header (while a column is being dragged, too).</summary>
    private void ConstrainFileListRowWidths()
    {
        // Only the rows, never every Grid of the list: just reading ColumnDefinitions of a Grid without columns (the box of the icon) creates them
        // without measuring it again, and arranging it then throws; the layout stops there and the list stays blank with its files in place
        foreach (var row in _items.GetVisualDescendants().OfType<FileListRow>())
        {
            for (var index = 0; index < _fileColumnWidths.Length; index++)
                row.ColumnDefinitions[index * 2].Width = new GridLength(_fileColumnWidths[index], GridUnitType.Pixel);
        }
    }

    private static readonly double[] DefaultFileColumnWidths = { 260, 130, 120, 90 };
    private static readonly double[] MinimumFileColumnWidths = { 120, 90, 70, 60 };
    private double[]? _fileColumnWidthsCache;
    private double[] _fileColumnWidths => _fileColumnWidthsCache ??= ParseFileColumnWidths(_config.ListColumnWidths);

    /// <summary>
    /// Columns of a fixed width in pixels, as in Anaquel for Windows (ListColumnWidths, «260,130,120,90»): dragging the line at the right of a header
    /// changes that column only; the list scrolls sideways when they do not fit.
    /// </summary>
    private void AddFileListColumns(Grid grid, bool header)
    {
        var widths = _fileColumnWidths;
        for (var index = 0; index < widths.Length; index++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[index], GridUnitType.Pixel) });
            if (index < widths.Length - 1) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8, GridUnitType.Pixel) });
        }
        if (!header) return;
        var headers = new[]
        {
            ("Nombre", FileSortKey.Name, HorizontalAlignment.Left),
            ("Modificado", FileSortKey.Modified, HorizontalAlignment.Left),
            ("Tipo", FileSortKey.Type, HorizontalAlignment.Left),
            ("Tamaño", FileSortKey.Size, HorizontalAlignment.Right),
        };
        for (var index = 0; index < headers.Length; index++)
        {
            AddFileListHeaderCell(grid, headers[index].Item1, index * 2, headers[index].Item2, headers[index].Item3);
            if (index < headers.Length - 1) grid.Children.Add(CreateColumnResizer(grid, index));
        }
    }

    /// <summary>The line between two headers: dragging it changes the width of the column on its left; releasing it saves the widths.</summary>
    private Control CreateColumnResizer(Grid header, int column)
    {
        var line = new Border { Width = 1, Background = MacIcons.DividerBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Avalonia.Thickness(0, 4) };
        var handle = new Border
        {
            Background = Avalonia.Media.Brushes.Transparent,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeWestEast),
            Child = line,
        };
        ToolTip.SetTip(handle, "Arrastra para cambiar el ancho de la columna");
        Grid.SetColumn(handle, column * 2 + 1);
        double startX = 0, startWidth = 0;
        var dragging = false;
        handle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            dragging = true;
            startX = e.GetPosition(this).X;
            startWidth = _fileColumnWidths[column];
            e.Pointer.Capture(handle);
            e.Handled = true;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            _fileColumnWidths[column] = Math.Clamp(startWidth + e.GetPosition(this).X - startX, MinimumFileColumnWidths[column], 1600);
            header.ColumnDefinitions[column * 2].Width = new GridLength(_fileColumnWidths[column], GridUnitType.Pixel);
            ConstrainFileListRowWidths();
            e.Handled = true;
        };
        handle.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
            PersistFileColumnWidths();
            e.Handled = true;
        };
        handle.PointerCaptureLost += (_, _) => { if (dragging) { dragging = false; PersistFileColumnWidths(); } };
        return handle;
    }

    /// <summary>Widths in pixels; the proportions of earlier versions (all small numbers) give the default widths.</summary>
    internal static double[] ParseFileColumnWidths(string? value)
    {
        var defaults = DefaultFileColumnWidths.ToArray();
        if (string.IsNullOrWhiteSpace(value)) return defaults;
        var parsed = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(part => double.TryParse(part, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var width) ? width : double.NaN).ToArray();
        if (parsed.Length != 4 || parsed.Any(width => !double.IsFinite(width) || width <= 0) || parsed.Max() <= 10) return defaults;
        return parsed.Select((width, index) => Math.Clamp(width, MinimumFileColumnWidths[index], 1600)).ToArray();
    }

    private void PersistFileColumnWidths()
    {
        _config.ListColumnWidths = string.Join(',', _fileColumnWidths.Select(width => Math.Round(width).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        try { SaveConfig(synchronizeSharedProfile: false); }
        catch (Exception ex) { _status.Text = "No se pudieron guardar los anchos de columna: " + ex.Message; }
    }

    private void AddFileListHeaderCell(Grid grid, string title, int column, FileSortKey sortKey, HorizontalAlignment alignment)
    {
        var button = new Button
        {
            Content = FileSortHeaderText(title, sortKey, _config.SortKey, _config.SortDescending),
            Tag = (title, sortKey),
            Padding = new Avalonia.Thickness(4, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = alignment,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Avalonia.Media.Brushes.Transparent,
            BorderThickness = new Avalonia.Thickness(0),
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
        };
        button.Click += (_, _) => SortByColumn(sortKey);
        grid.Children.Add(button);
        Grid.SetColumn(button, column);
    }

    private static void AddFileListCell(Grid grid, string text, int column, Avalonia.Media.TextAlignment alignment, bool bold = false)
    {
        var cell = new TextBlock
        {
            Text = text,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            TextAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Avalonia.Thickness(4, 0),
            FontWeight = bold ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal,
        };
        grid.Children.Add(cell);
        Grid.SetColumn(cell, column);
    }

    private static string FileTypeLabel(FileEntry entry) => MacFileKinds.Of(entry.IsDirectory, entry.Type).Description;

    private static string FileTypeColumnLabel(FileEntry entry)
    {
        if (entry.IsDirectory) return "Carpeta";
        return entry.Type.ToLowerInvariant() switch
        {
            ".pdf" => "PDF",
            ".doc" or ".docx" or ".docm" or ".dot" or ".dotx" or ".odt" or ".rtf" => "Documento",
            ".xls" or ".xlsx" or ".xlsm" or ".ods" => "Hoja de cálculo",
            ".csv" or ".tsv" => "CSV/TSV",
            ".ppt" or ".pptx" or ".pptm" or ".odp" => "Presentación",
            ".txt" or ".log" => "Texto",
            ".md" or ".markdown" => "Markdown",
            ".html" or ".htm" or ".mhtml" => "Web",
            ".xml" or ".json" or ".yaml" or ".yml" or ".cs" or ".js" or ".ts" or ".py" or ".css" or ".sql" or ".ps1" or ".sh" or ".bat" => "Código",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".webp" or ".svg" or ".heic" or ".ico" => "Imagen",
            ".mp3" or ".m4a" or ".wav" or ".flac" or ".ogg" or ".opus" or ".aac" or ".wma" or ".m4b" or ".aiff" or ".amr" => "Audio",
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" or ".m4v" => "Vídeo",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz" => "Comprimido",
            ".epub" or ".mobi" or ".azw3" => "Libro electrónico",
            _ => entry.Type.Length > 1 ? entry.Type[1..].ToUpperInvariant() : "Fichero",
        };
    }

    private void UpdateFileListSummary()
    {
        if (_items.ItemsSource is not IEnumerable<FileEntry> entries)
        {
            _fileListSummary.IsVisible = false;
            return;
        }

        var all = entries.ToArray();
        var selected = _items.SelectedItems?.OfType<FileEntry>().ToArray() ?? Array.Empty<FileEntry>();
        var text = $"{all.Length} {(all.Length == 1 ? "elemento" : "elementos")}";
        if (selected.Length > 0)
        {
            var size = selected.Where(entry => !entry.IsDirectory).Sum(entry => entry.Size);
            text += $" · {selected.Length} {(selected.Length == 1 ? "seleccionado" : "seleccionados")}";
            if (size > 0) text += $" ({FileEntry.FormatSize(size)})";
        }
        _fileListSummary.Text = text;
        _fileListSummary.IsVisible = true;
    }

    internal static bool ShouldUseIconView(IEnumerable? itemsSource, string mode) =>
        mode == "icons" && itemsSource is IEnumerable<FileEntry>;

    internal static Panel CreateFileItemsPanel(bool icons) => icons
        ? new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemWidth = 140,
            ItemHeight = 116,
            ItemSpacing = 4,
            LineSpacing = 4,
        }
        : new VirtualizingStackPanel { Orientation = Orientation.Vertical };

    private void SetFileViewMode(string mode)
    {
        if (mode is not ("list" or "icons") || string.Equals(_config.ViewMode, mode, StringComparison.Ordinal)) return;
        var previousMode = _config.ViewMode;
        var source = _items.ItemsSource;
        var selection = _items.SelectedItems?.Cast<object>().ToArray() ?? Array.Empty<object>();
        _config.ViewMode = mode;
        _items.ItemsSource = null;
        ApplyFileViewMode();
        _items.ItemsSource = source as IEnumerable;
        foreach (var item in selection)
            if (_items.Items.Contains(item)) _items.SelectedItems?.Add(item);
        try
        {
            SaveConfig(synchronizeSharedProfile: false);
            _ = ShowSelectedPreviewAsync();
        }
        catch (Exception ex)
        {
            _config.ViewMode = previousMode;
            _items.ItemsSource = null;
            ApplyFileViewMode();
            _items.ItemsSource = source as IEnumerable;
            foreach (var item in selection)
                if (_items.Items.Contains(item)) _items.SelectedItems?.Add(item);
            _status.Text = "No se pudo guardar la vista: " + ex.Message;
        }
    }

    private void ShowCurrentFolder() => _ = ShowCurrentFolderAsync();

    /// <summary>The entry to select when the list comes back after a deletion or a move out of it (macOS leaves nothing selected).</summary>
    private string? _selectAfterRefreshPath;
    private string? _selectAfterRefreshFolder;

    /// <summary>Two refreshes can overlap (the command's and the watcher's): the second one still knows the list had the focus.</summary>
    private DateTime _keepListFocusUntil;
    private DateTime _selectAfterRefreshUntil;

    /// <summary>
    /// Before sending to the Trash or moving away: remembers the entry that takes the place of the first one leaving (the next one still
    /// there, or the one before if nothing is left after), as Scrinium for Windows does, so the keyboard can go on from there.
    /// </summary>
    private void RememberEntryAfter(IEnumerable<string> leaving)
    {
        _selectAfterRefreshPath = null;
        if (_items.ItemsSource is not IEnumerable<FileEntry> || _listedFolderPath is null) return;
        var gone = leaving.ToArray();
        var entries = _items.Items.OfType<FileEntry>().ToList();
        bool Leaves(FileEntry entry) => gone.Any(path => PathsEqual(path, entry.FullPath));
        var first = entries.FindIndex(Leaves);
        if (first < 0) return;
        var follower = entries.Skip(first + 1).FirstOrDefault(entry => !Leaves(entry)) ??
                       entries.Take(first).LastOrDefault(entry => !Leaves(entry));
        _selectAfterRefreshPath = follower?.FullPath;
        _selectAfterRefreshFolder = _listedFolderPath;
        // The folder watcher may list the folder again while the files are still leaving: the entry waits for the refresh that finds them gone
        _selectAfterRefreshUntil = DateTime.UtcNow.AddSeconds(30);
    }

    /// <summary>Selects the remembered entry, scrolls to it and gives it the keyboard focus.</summary>
    private void SelectRememberedEntry(string folder, IReadOnlyList<FileEntry> entries)
    {
        var path = _selectAfterRefreshPath;
        _selectAfterRefreshPath = null;
        if (path is null || DateTime.UtcNow > _selectAfterRefreshUntil || _selectAfterRefreshFolder is null ||
            !PathsEqual(_selectAfterRefreshFolder, folder) || entries.FirstOrDefault(candidate => PathsEqual(candidate.FullPath, path)) is not { } entry) return;
        _items.SelectedItems?.Clear();
        _items.SelectedItem = entry;
        _items.ScrollIntoView(entry);
        _keepListFocusUntil = DateTime.UtcNow.AddSeconds(2);
        _ = FocusEntryWhenRealizedAsync(entry);
    }

    /// <summary>
    /// The arrow keys move from the row that has the keyboard focus, not from the selection: the new row gets it once the list has created it
    /// (after layout, which takes a few frames once the list has been filled again).
    /// </summary>
    private async Task FocusEntryWhenRealizedAsync(FileEntry entry)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(attempt == 0 ? 0 : 50);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (!ReferenceEquals(_items.SelectedItem, entry)) return;
            if (_items.ContainerFromItem(entry) is not { } container) continue;
            container.Focus(NavigationMethod.Directional);
            if (container.IsFocused || container.IsKeyboardFocusWithin) return;
        }
        if (ReferenceEquals(_items.SelectedItem, entry)) _items.Focus();
    }

    /// <summary>What was selected when the refresh in progress emptied the list: another refresh on top of it would find nothing to keep.</summary>
    private string[] _selectionBeingKept = Array.Empty<string>();

    private async Task ShowCurrentFolderAsync()
    {
        _searchCancellation?.Cancel();
        var overlaps = _folderListLoadCts is not null;
        _folderListLoadCts?.Cancel();
        if (string.IsNullOrWhiteSpace(_currentFolderPath)) return;
        var folderPath = Path.GetFullPath(_currentFolderPath);
        var definition = _currentDefinition;
        if (!Directory.Exists(folderPath))
        {
            var root = definition?.BaseRoot ?? _inboxDirectory;
            var fallback = ClosestExistingFolder(folderPath, root);
            if (fallback is not null && (definition is null || _config.Bases.Contains(definition)))
                SetCurrentFolder(fallback, definition, recordHistory: false);
            else RefreshTree();
            return;
        }

        var sameFolder = _listedFolderPath is not null && PathsEqual(_listedFolderPath, folderPath) &&
                         _items.ItemsSource is IEnumerable<FileEntry>;
        var selectedPaths = sameFolder
            ? _items.SelectedItems?.OfType<FileEntry>().Select(entry => entry.FullPath).ToArray() ?? Array.Empty<string>()
            : Array.Empty<string>();
        if (sameFolder && overlaps && selectedPaths.Length == 0) selectedPaths = _selectionBeingKept;
        _selectionBeingKept = selectedPaths;
        // Listing the folder again (the folder watcher does it while files leave) rebuilds the rows and drops the keyboard focus with them
        var listHadFocus = sameFolder && (_items.IsKeyboardFocusWithin || _keepListFocusUntil > DateTime.UtcNow);
        if (listHadFocus) _keepListFocusUntil = DateTime.UtcNow.AddSeconds(2);
        var loadingStatus = sameFolder ? null : "Cargando carpeta: " + Path.GetFileName(folderPath);
        var loadCancellation = new CancellationTokenSource();
        _folderListLoadCts = loadCancellation;
        _currentFolderWatcher.Watch(folderPath);
        _previewHost.Content = _preview;
        if (_feedImagesMenuItem is not null) _feedImagesMenuItem.IsEnabled = false;
        if (_editInboxOfficeContextItem is not null) _editInboxOfficeContextItem.IsEnabled = false;
        _toggleReadFeedButton.IsEnabled = false;
        _markReadButton.IsEnabled = false;
        _fullArticleButton.IsEnabled = false;
        _savePdfButton.IsEnabled = false;
        _summaryButton.IsEnabled = false;
        _translateButton.Content = _feedTranslationCancellation is null ? "Traducir al español" : "Cancelar traducción";
        _translateButton.IsEnabled = _feedTranslationCancellation is not null;
        _revealButton.IsEnabled = false;
        _openButton.IsEnabled = false;
        _organizePdfPagesButton.IsEnabled = false;
        _combinePdfButton.IsEnabled = false;
        _copyToInboxButton.IsEnabled = false;
        _moveToInboxButton.IsEnabled = false;
        _copyToFolderButton.IsEnabled = false;
        _moveToFolderButton.IsEnabled = false;
        _editInboxNoteButton.IsEnabled = false;
        _updateIndexButton.IsEnabled = definition is not null;
        _rebuildIndexButton.IsEnabled = definition is not null;
        _removeFeedButton.IsEnabled = false;
        _removeBaseButton.IsEnabled = definition is not null;
        _editFeedButton.IsEnabled = false;
        _indexSettingsButton.IsEnabled = definition is not null;
        var inboxView = IsWithinRoot(folderPath, _inboxDirectory);
        _preview.Text = inboxView
            ? "Selecciona un fichero para previsualizar su texto. La vista previa no modifica el original."
            : "Selecciona un fichero para previsualizar su texto. La base se trata como solo lectura.";
        _location.Text = folderPath;
        if (loadingStatus is not null) _status.Text = loadingStatus;
        _items.ItemsSource = Array.Empty<FileEntry>();
        try
        {
            var sortKey = _config.SortKey;
            var descending = _config.SortDescending;
            var entries = await Task.Run(() => ReadCurrentFolderEntries(folderPath, sortKey, descending, loadCancellation.Token),
                loadCancellation.Token);
            if (loadCancellation.IsCancellationRequested || !ReferenceEquals(_folderListLoadCts, loadCancellation) ||
                !PathsEqual(_currentFolderPath ?? "", folderPath) || _items.ItemsSource is not IEnumerable<FileEntry>) return;

            _items.ItemsSource = entries;
            _listedFolderPath = folderPath;
            var retainedPaths = MacFileListRefreshPolicy.RetainExistingSelection(
                selectedPaths, entries.Select(entry => entry.FullPath), PathsEqual);
            _items.SelectedItems?.Clear();
            foreach (var retainedPath in retainedPaths)
            {
                var entry = entries.FirstOrDefault(candidate => PathsEqual(candidate.FullPath, retainedPath));
                if (entry is not null) _items.SelectedItems?.Add(entry);
            }
            if (_items.SelectedItems is not { Count: > 0 }) SelectRememberedEntry(folderPath, entries);
            else if (listHadFocus && _items.SelectedItem is FileEntry focusedEntry) _ = FocusEntryWhenRealizedAsync(focusedEntry);
            var countText = inboxView ? "Inbox local" : definition?.Name ?? "Carpeta";
            var shouldUpdateCount = loadingStatus is not null
                ? string.Equals(_status.Text, loadingStatus, StringComparison.Ordinal)
                : MacFolderEntryCountStatus.ShouldRefresh(_status.Text, countText);
            if (shouldUpdateCount)
                _status.Text = MacFolderEntryCountStatus.Format(countText, entries.Count, readOnly: !inboxView);
        }
        catch (OperationCanceledException) when (loadCancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_folderListLoadCts, loadCancellation) && PathsEqual(_currentFolderPath ?? "", folderPath))
            {
                _items.ItemsSource = Array.Empty<FileEntry>();
                if (loadingStatus is not null && string.Equals(_status.Text, loadingStatus, StringComparison.Ordinal))
                    _status.Text = "No se pudo enumerar la carpeta: " + ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_folderListLoadCts, loadCancellation)) _folderListLoadCts = null;
            loadCancellation.Dispose();
        }
    }

    private static IReadOnlyList<FileEntry> ReadCurrentFolderEntries(
        string folderPath, FileSortKey sortKey, bool descending, CancellationToken cancellationToken)
    {
        var entries = new List<FileEntry>();
        var directories = MacDirectoryListing.ReadVisible(() => Directory.EnumerateDirectories(folderPath),
            IsVisibleFileListEntry, cancellationToken, sortResults: false);
        foreach (var path in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { entries.Add(FileEntry.Directory(path)); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException) { }
        }
        var files = MacDirectoryListing.ReadVisible(() => Directory.EnumerateFiles(folderPath),
            IsVisibleFileListEntry, cancellationToken, sortResults: false);
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { entries.Add(FileEntry.File(path)); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException) { }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return SortFileEntriesWithCancellation(entries, sortKey, descending, cancellationToken);
    }

    private void OnItemDoubleTapped(RoutedEventArgs e)
    {
        if (ResolveDoubleTappedListItem(e.Source) is not { } item) return;
        _items.SelectedItem = item;
        OpenSelectedEntry();
    }

    internal static object? ResolveDoubleTappedListItem(object? source)
    {
        var row = source is Avalonia.Visual visual
            ? visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)
            : null;
        return row?.DataContext is FileEntry or SearchHit or DevonthinkItem ? row.DataContext : null;
    }

    private bool IsFileListKeySource(object? source) => IsFileListKeySource(source, _items);

    private bool IsTreeKeySource(object? source) =>
        source is Avalonia.Visual visual &&
        ReferenceEquals(visual.FindAncestorOfType<TreeView>(includeSelf: true), _tree);

    internal static bool IsFileListKeySource(object? source, ListBox list) =>
        source is Avalonia.Visual visual && ReferenceEquals(visual.FindAncestorOfType<ListBox>(includeSelf: true), list);

    private static ListBox CreateFileListControl()
    {
        var list = new ListBox
        {
            IsTextSearchEnabled = true,
            Background = Brushes.Transparent,
        };
        TextSearch.SetTextBinding(list, new Binding(nameof(FileEntry.SearchText)));
        return list;
    }

    internal enum FileListKeyCommand { Open, NavigateUp, Refresh, SelectAll, Rename, Trash }

    internal static bool IsFeedShortcutModifiers(KeyModifiers modifiers) =>
        modifiers is KeyModifiers.None or KeyModifiers.Shift;

    internal static FileListKeyCommand? ResolveFileListKeyCommand(Key key, KeyModifiers modifiers)
    {
        if (modifiers == KeyModifiers.None)
        {
            return key switch
            {
                Key.Enter => FileListKeyCommand.Open,
                Key.Back => FileListKeyCommand.NavigateUp,
                Key.F5 => FileListKeyCommand.Refresh,
                Key.F2 => FileListKeyCommand.Rename,
                Key.Delete => FileListKeyCommand.Trash,
                _ => null,
            };
        }
        if (modifiers == KeyModifiers.Meta && key == Key.A) return FileListKeyCommand.SelectAll;
        // ⌘⌫ is «Move to Trash» in the Finder: the Mac keyboard has no Supr key
        return modifiers == KeyModifiers.Meta && key == Key.Back ? FileListKeyCommand.Trash : null;
    }

    private static bool IsTextFile(string path)
    {
        var extension = Path.GetExtension(path);
        return new[] { ".txt", ".md", ".csv", ".json", ".xml", ".log", ".yaml", ".yml", ".ini", ".config" }
            .Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsMarkdownFile(string path) =>
        Path.GetExtension(path) is { } extension && (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase));

    private static bool IsHtmlSourceFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".htm", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEditableInboxTextFile(string path) => IsTextFile(path) || IsHtmlSourceFile(path);

    private static List<string> GetSubdirectories(string path)
        => MacDirectoryListing.ReadVisible(() => Directory.EnumerateDirectories(path), IsVisibleFileListEntry);

    private static bool HasVisibleSubdirectories(string path)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(path))
                if (IsVisibleFileListEntry(directory)) return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
        return false;
    }

    private static List<string> GetFiles(string path)
        => MacDirectoryListing.ReadVisible(() => Directory.EnumerateFiles(path), IsVisibleFileListEntry);

    internal static bool IsVisibleFileListEntry(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                return false;
            var name = Path.GetFileName(path);
            return !(name.StartsWith("~", StringComparison.Ordinal) &&
                     name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private void SetFileSort(FileSortKey sortKey)
    {
        if (_config.SortKey == sortKey) return;
        _config.SortKey = sortKey;
        _config.SortDescending = false;
        SaveConfig(synchronizeSharedProfile: false);
        UpdateFileListSortIndicators();
        ShowCurrentFolder();
    }

    private void SortByColumn(FileSortKey sortKey)
    {
        if (_config.SortKey == sortKey) ToggleFileSortDirection();
        else SetFileSort(sortKey);
    }

    private void ToggleFileSortDirection()
    {
        _config.SortDescending = !_config.SortDescending;
        SaveConfig(synchronizeSharedProfile: false);
        UpdateFileListSortIndicators();
        ShowCurrentFolder();
    }

    internal static string FileSortHeaderText(string title, FileSortKey key, FileSortKey selectedKey, bool descending) =>
        key != selectedKey ? title : title + (descending ? " ▼" : " ▲");

    private void UpdateFileListSortIndicators()
    {
        foreach (var button in _fileListHeader.Children.OfType<Button>())
            if (button.Tag is ValueTuple<string, FileSortKey> data)
                button.Content = FileSortHeaderText(data.Item1, data.Item2, _config.SortKey, _config.SortDescending);
    }

    internal static IReadOnlyList<FileEntry> SortFileEntries(IEnumerable<FileEntry> entries, FileSortKey sortKey, bool descending) =>
        SortFileEntriesCore(entries, sortKey, descending, CancellationToken.None);

    private static IReadOnlyList<FileEntry> SortFileEntriesWithCancellation(
        IEnumerable<FileEntry> entries, FileSortKey sortKey, bool descending, CancellationToken cancellationToken) =>
        SortFileEntriesCore(entries, sortKey, descending, cancellationToken);

    private static IReadOnlyList<FileEntry> SortFileEntriesCore(
        IEnumerable<FileEntry> entries, FileSortKey sortKey, bool descending, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var direction = descending ? -1 : 1;
        var comparison = Comparer<FileEntry>.Create((left, right) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = sortKey switch
            {
                FileSortKey.Modified => left.Modified.CompareTo(right.Modified),
                FileSortKey.Type => string.Compare(FileTypeLabel(left), FileTypeLabel(right), StringComparison.CurrentCultureIgnoreCase),
                FileSortKey.Size => left.Size.CompareTo(right.Size),
                _ => ImageFolder.NaturalCompare(left.Name, right.Name),
            };
            return value == 0 ? ImageFolder.NaturalCompare(left.Name, right.Name) : value * direction;
        });
        return entries.OrderBy(entry => entry.IsDirectory ? 0 : 1)
            .ThenBy(entry => entry, comparison).ToArray();
    }
}
