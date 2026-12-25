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
    private async Task AddFeedAsync()
    {
        var source = await new FeedSourceDialog().ShowDialog<FeedSource?>(this);
        if (source is null) return;
        if (_config.Feeds.Any(f => string.Equals(f.Url, source.Url, StringComparison.OrdinalIgnoreCase)))
        {
            _status.Text = "Ese feed ya está añadido.";
            return;
        }

        _config.Feeds.Add(source);
        SaveConfig();
        RefreshTree();
        _status.Text = $"Feed «{source.Name}» añadido. Selecciónalo en el árbol para cargar sus entradas.";
    }

    private async Task ImportFeedsOpmlAsync()
    {
        var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar suscripciones OPML",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("OPML") { Patterns = new[] { "*.opml", "*.xml" } } },
        });
        if (selected.Count == 0) return;
        using var selectedFile = selected[0];
        try
        {
            await using var stream = await selectedFile.OpenReadAsync();
            var imported = OpmlFeedStore.Read(stream);
            var known = new HashSet<string>(_config.Feeds.Select(feed => feed.Url), StringComparer.OrdinalIgnoreCase);
            var additions = imported.Where(feed => known.Add(feed.Url)).ToArray();
            if (additions.Length > 0)
            {
                _config.Feeds.AddRange(additions);
                SaveConfig();
                RefreshTree();
            }
            _status.Text = additions.Length == 0
                ? $"El OPML contenía {imported.Count} feed(s); no había suscripciones nuevas."
                : $"Importados {additions.Length} feed(s) nuevos; {imported.Count - additions.Length} ya estaban configurados.";
        }
        catch (Exception ex) { _status.Text = "No se pudo importar el OPML: " + ex.Message; }
    }

    private async Task ImportFeedsFromDeskPanelAsync()
    {
        var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar feeds desde DeskPanel",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Configuración DeskPanel JSON") { Patterns = new[] { "*.json" } } },
        });
        if (selected.Count == 0) return;
        using var selectedFile = selected[0];
        try
        {
            await using var stream = await selectedFile.OpenReadAsync();
            var imported = DeskPanelFeedImporter.Read(stream);
            var known = new HashSet<string>(_config.Feeds.Select(feed => feed.Url), StringComparer.OrdinalIgnoreCase);
            var additions = imported.Where(feed => known.Add(feed.Url)).ToList();
            if (additions.Count > 0)
            {
                _config.Feeds.AddRange(additions);
                try { SaveConfig(); }
                catch
                {
                    foreach (var addition in additions) _config.Feeds.Remove(addition);
                    throw;
                }
                RefreshTree();
            }
            _status.Text = additions.Count == 0
                ? $"DeskPanel contenía {imported.Count} feed(s); no había suscripciones nuevas."
                : $"Importados {additions.Count} feed(s) nuevos desde DeskPanel; {imported.Count - additions.Count} ya estaban configurados.";
        }
        catch (Exception ex) { _status.Text = "No se pudieron importar los feeds de DeskPanel: " + ex.Message; }
    }

    private async Task ExportFeedsOpmlAsync()
    {
        if (_config.Feeds.Count == 0) { _status.Text = "No hay feeds que exportar."; return; }
        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar suscripciones OPML",
            SuggestedFileName = "scrinium-feeds.opml",
            DefaultExtension = "opml",
            FileTypeChoices = new[] { new FilePickerFileType("OPML") { Patterns = new[] { "*.opml" } } },
        });
        if (file is null) return;
        try
        {
            await using var stream = await file.OpenWriteAsync();
            OpmlFeedStore.Write(stream, _config.Feeds);
            _status.Text = $"Exportadas {_config.Feeds.Count} suscripciones: {file.Name}";
        }
        catch (Exception ex) { _status.Text = "No se pudo exportar el OPML: " + ex.Message; }
    }

    private void RemoveSelectedFeed()
    {
        if (_tree.SelectedItem is not TreeViewItem { Tag: FeedTag { Source: { } source } }) return;
        _config.Feeds.Remove(source);
        SaveConfig();
        RefreshTree();
        _items.ItemsSource = Array.Empty<FeedListItem>();
        _preview.Text = "";
        _status.Text = $"Feed «{source.Name}» quitado de la configuración local.";
    }

    private async Task EditSelectedFeedAsync()
    {
        if (_tree.SelectedItem is not TreeViewItem { Tag: FeedTag { Source: { } source } }) return;
        var updated = await new FeedSourceDialog(source).ShowDialog<FeedSource?>(this);
        if (updated is null) return;
        if (_config.Feeds.Any(f => !ReferenceEquals(f, source) && string.Equals(f.Url, updated.Url, StringComparison.OrdinalIgnoreCase)))
        {
            _status.Text = "Ya hay otro feed configurado con esa dirección.";
            return;
        }
        var index = _config.Feeds.IndexOf(source);
        if (index < 0) return;
        _config.Feeds[index] = updated;
        SaveConfig();
        RefreshTree();
        _status.Text = $"Feed actualizado: «{updated.Name}». Selecciónalo en el árbol para cargar sus entradas.";
    }

    private async Task RefreshSelectedFeedAsync()
    {
        if (_tree.SelectedItem is not TreeViewItem { Tag: FeedTag feedTag })
        {
            _status.Text = "Selecciona «Feeds» o una fuente en el árbol.";
            return;
        }
        await LoadFeedsAsync(feedTag.Source);
    }

    private async Task LoadFeedsAsync(FeedSource? source)
    {
        _lastFeedLoadErrors = Array.Empty<string>();
        _feedTranslationCancellation?.Cancel();
        _feedTranslations.Clear();
        _previewHost.Content = _preview;
        if (_feedImagesMenuItem is not null) _feedImagesMenuItem.IsEnabled = false;
        _feedLoadCts?.Cancel();
        var loadCts = new CancellationTokenSource();
        _feedLoadCts = loadCts;
        var cancellationToken = loadCts.Token;
        var sources = source is null ? _config.Feeds.ToArray() : new[] { source };
        if (sources.Length == 0)
        {
            _feedItems = new ObservableCollection<FeedListItem>();
            _items.ItemsSource = _feedItems;
            _loadedFeedEntries = Array.Empty<FeedEntry>();
            _toggleReadFeedButton.IsEnabled = false;
            _location.Text = "Feeds";
            _preview.Text = "Añade una fuente RSS o Atom para ver sus artículos.";
            _status.Text = "No hay feeds configurados.";
            if (ReferenceEquals(_feedLoadCts, loadCts)) _feedLoadCts = null;
            loadCts.Dispose();
            SetBusy(false);
            return;
        }

        _feedItems = new ObservableCollection<FeedListItem>();
        _items.ItemsSource = _feedItems;
        _loadedFeedEntries = Array.Empty<FeedEntry>();
        _preview.Text = "Descargando las entradas del feed…";
        var entries = new List<FeedEntry>();
        var errors = new List<string>();
        SetBusy(true, source is null ? "Actualizando feeds…" : $"Actualizando «{source.Name}»…");
        _markReadButton.IsEnabled = false;
        _fullArticleButton.IsEnabled = false;
        _savePdfButton.IsEnabled = false;
        _summaryButton.IsEnabled = false;
        _translateButton.Content = _feedTranslationCancellation is null ? "Traducir al español" : "Cancelar traducción";
        _translateButton.IsEnabled = _feedTranslationCancellation is not null;
        _ocrTextButton.IsEnabled = false;
        _ocrPdfButton.IsEnabled = false;
        _revealButton.IsEnabled = false;
        _copyToInboxButton.IsEnabled = false;
        _moveToInboxButton.IsEnabled = false;
        try
        {
            // Load independent feeds concurrently, with a small cap so a large
            // subscription list does not turn into hundreds of open requests.
            _readState.Merge();
            var completed = 0;
            await foreach (var result in FeedLoadCoordinator.LoadAsCompletedAsync(sources, ReadFeedAsync, 8, cancellationToken))
            {
                entries.AddRange(result.Entries);
                if (result.Error is null) _feedEntryCache[result.Source.Url] = result.Entries;
                if (result.Error is not null) errors.Add(result.Source.Name + ": " + result.Error);
                completed++;
                _loadedFeedEntries = entries;
                foreach (var entry in result.Entries)
                {
                    var item = new FeedListItem(entry, _readState.IsRead(entry));
                    if (_showReadFeedEntries || !item.IsRead)
                    {
                        var insertionIndex = FeedEntryOrder.FindInsertionIndex(_feedItems, current => current.Entry,
                            entry, _config.FeedOldestFirst);
                        _feedItems.Insert(insertionIndex, item);
                    }
                }
                _toggleReadFeedButton.IsEnabled = _loadedFeedEntries.Count > 0;
                _status.Text = $"Cargados {completed} de {sources.Length} feeds; {_loadedFeedEntries.Count} entradas recibidas…";
            }

            _lastFeedLoadErrors = errors;
            UpdateFeedTreeUnreadSuffixes();
            _loadedFeedEntries = OrderFeedEntries(entries, _config.FeedOldestFirst);
            _feedEntriesShownUnread = _loadedFeedEntries.Where(entry => !_readState.IsRead(entry)).Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            RefreshFeedItems();
            _folderListLoadCts?.Cancel();
            _currentFolderPath = null;
            SetSearchScopeContext(null);
            _location.Text = source is null ? "Feeds · todas las fuentes" : $"Feeds · {source.Name}";
            _previewHost.Content = _preview;
            UpdateFeedEmptyStatePreview();
            // After the empty-state text, or it would hide the entry just selected (the preview stayed empty until another entry was picked)
            if (_config.FeedOldestFirst && _items.ItemCount > 0)
            {
                MoveFeedSelection(0);
                // Selecting the entry that was already selected raises no change, so it is shown here
                if (_items.SelectedItem is FeedListItem) _ = ShowSelectedPreviewAsync();
            }
            var visibilityStatus = GetFeedVisibilityStatus();
            _status.Text = errors.Count == 0
                ? visibilityStatus + " Estado de lectura guardado localmente."
                : visibilityStatus + " Errores: " + string.Join(" · ", errors);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_feedLoadCts, loadCts))
            {
                _feedLoadCts = null;
                SetBusy(false);
            }
            loadCts.Dispose();
        }
    }

    private async Task<IReadOnlyList<FeedEntry>> ReadFeedAsync(FeedSource source, CancellationToken ct)
    {
        if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("La URL debe usar http o https.");
        return await _feedReader.ReadAsync(uri.AbsoluteUri, source.Name, ct);
    }

    private void RefreshFeedItems()
    {
        _feedItems = new ObservableCollection<FeedListItem>(_loadedFeedEntries.Select(entry => new FeedListItem(entry, _readState.IsRead(entry)))
            .Where(item => _showReadFeedEntries || !item.IsRead || _feedEntriesShownUnread.Contains(item.Entry.Id)));
        _items.ItemsSource = _feedItems;
        _toggleReadFeedButton.Content = _showReadFeedEntries ? "Ocultar leídas" : "Mostrar leídas";
        _toggleReadFeedButton.IsEnabled = _loadedFeedEntries.Count > 0;
    }

    private void UpdateFeedTreeUnreadSuffixes()
    {
        var root = _tree.Items.OfType<TreeViewItem>().FirstOrDefault(item => item.Tag is FeedTag { IsAll: true });
        if (root is null) return;
        var sources = root.Items.OfType<TreeViewItem>()
            .Select(item => item.Tag is FeedTag { Source: { } source } ? source : null)
            .Where(source => source is not null).Cast<FeedSource>().ToArray();
        var snapshot = FeedTreeStatusService.CalculateUnreadCountsByEntry(sources, _feedEntryCache, _readState.IsRead);
        foreach (var child in root.Items.OfType<TreeViewItem>())
        {
            if (child.Tag is not FeedTag { Source: { } source }) continue;
            if (!snapshot.CountsByUrl.TryGetValue(source.Url, out var unread) || unread is null) continue;
            child.Header = $"{source.Name} ({unread.Value})";
        }
        root.Header = snapshot.TotalUnread > 0 ? $"Feeds ({snapshot.TotalUnread})" : "Feeds";
    }

    private string GetFeedVisibilityStatus()
    {
        var total = _loadedFeedEntries.Count;
        var visible = _items.ItemCount;
        var hidden = Math.Max(0, total - visible);
        if (total == 0) return "Feed cargado: no se encontraron entradas.";
        if (hidden == 0) return $"{total} entradas cargadas y visibles.";
        if (visible == 0)
            return $"{total} entradas cargadas; todas están marcadas como leídas y ocultas. Pulsa «Mostrar leídas» para verlas.";
        return $"{total} entradas cargadas; {visible} no leídas visibles y {hidden} leídas ocultas.";
    }

    private void UpdateFeedEmptyStatePreview()
    {
        _preview.Text = _items.ItemCount > 0
            ? "Selecciona una entrada para leerla. Los artículos se muestran con el motor nativo de macOS, con sus imágenes; Feeds ▸ «Desactivar imágenes externas» las quita en uno."
            : FeedEmptyState.Message(_loadedFeedEntries.Count, _items.ItemCount, _showReadFeedEntries, _lastFeedLoadErrors);
    }

    private void ToggleReadFeedEntries()
    {
        var selectedId = (_items.SelectedItem as FeedListItem)?.Entry.Id;
        _showReadFeedEntries = !_showReadFeedEntries;
        // Hiding read entries is asked for now: those read since the feed was opened go too
        if (!_showReadFeedEntries) _feedEntriesShownUnread = _loadedFeedEntries.Where(entry => !_readState.IsRead(entry)).Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        RefreshFeedItems();
        if (_items.SelectedItem is null) UpdateFeedEmptyStatePreview();
        _status.Text = GetFeedVisibilityStatus();
        if (selectedId is not null) _items.SelectedItem = _items.Items.OfType<FeedListItem>().FirstOrDefault(item => item.Entry.Id == selectedId);
    }

    private void MoveFeedSelection(int offset)
    {
        var next = ResolveFeedSelectionIndex(_items.SelectedIndex, _items.ItemCount, offset);
        if (next < 0) return;
        _items.SelectedIndex = next;
        if (_items.SelectedItem is { } selected) _items.ScrollIntoView(selected);
    }

    internal static int ResolveFeedSelectionIndex(int selectedIndex, int itemCount, int offset)
    {
        if (itemCount <= 0) return -1;
        if (offset == int.MinValue) return 0;
        if (offset == int.MaxValue) return itemCount - 1;
        if (selectedIndex < 0) return offset < 0 ? itemCount - 1 : 0;
        return Math.Clamp(selectedIndex + offset, 0, itemCount - 1);
    }

    private void ReadAndMoveFeedSelection()
    {
        if (_config.FeedAutoReadOnNext && _items.SelectedItem is FeedListItem item && !item.IsRead)
        {
            var index = _items.SelectedIndex;
            var hasNextEntry = index >= 0 && index < _items.ItemCount - 1;
            _readState.MarkRead(item.Entry);
            UpdateFeedTreeUnreadSuffixes();
            try { _readState.Save(); }
            catch (Exception ex) { _status.Text = "No se pudo guardar el estado de lectura: " + ex.Message; }
            RefreshFeedItems();
            // The entry just read stays in the list until the feed is left, so the next one is one row below
            _items.SelectedIndex = ResolveFeedAdvanceIndex(index, _items.ItemCount, currentRemainsVisible: true, hasNextEntry);
            if (_items.SelectedItem is { } selected) _items.ScrollIntoView(selected);
            return;
        }
        MoveFeedSelection(1);
    }

    private async Task PageDownFeedPreviewAsync()
    {
        if (_feedWebView is null)
        {
            ReadAndMoveFeedSelection();
            return;
        }

        try
        {
            var result = await _feedWebView.InvokeScript(
                "(() => { const e = document.scrollingElement || document.documentElement; " +
                "const end = e.scrollTop + e.clientHeight >= e.scrollHeight - 2; " +
                "if (!end) window.scrollBy(0, Math.round(window.innerHeight * 0.9)); " +
                "return end ? 'next' : 'scrolled'; })()");
            if (result?.Contains("next", StringComparison.OrdinalIgnoreCase) == true)
                ReadAndMoveFeedSelection();
        }
        catch
        {
            // If the native web view has not finished loading, retain Space's useful fallback.
            ReadAndMoveFeedSelection();
        }
    }

    internal static IReadOnlyList<FeedEntry> OrderFeedEntries(IEnumerable<FeedEntry> entries, bool oldestFirst) => oldestFirst
        ? entries.OrderBy(entry => entry.Published ?? DateTimeOffset.MaxValue).ToArray()
        : entries.OrderByDescending(entry => entry.Published ?? DateTimeOffset.MinValue).ToArray();

    internal static int ResolveFeedAdvanceIndex(int currentIndex, int itemCountAfter, bool currentRemainsVisible, bool hadNextEntry)
    {
        if (itemCountAfter <= 0 || (!currentRemainsVisible && !hadNextEntry)) return -1;
        var target = currentIndex + (currentRemainsVisible ? 1 : 0);
        return Math.Clamp(target, 0, itemCountAfter - 1);
    }

    private void ToggleSelectedReadState()
    {
        if (_items.SelectedItem is not FeedListItem item) return;
        if (item.IsRead) _readState.MarkUnread(item.Entry);
        else _readState.MarkRead(item.Entry);
        try
        {
            _readState.Save();
            UpdateFeedTreeUnreadSuffixes();
            RefreshFeedItems();
            _items.SelectedItem = _items.Items.OfType<FeedListItem>().FirstOrDefault(x => x.Entry.Id == item.Entry.Id);
            _status.Text = item.IsRead ? "Entrada marcada como no leída." : "Entrada marcada como leída.";
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar el estado de lectura local: " + ex.Message; }
    }

    private void MarkCurrentFeedRead()
    {
        if (_loadedFeedEntries.Count == 0) return;
        foreach (var entry in _loadedFeedEntries) _readState.MarkRead(entry);
        try
        {
            _readState.Save();
            UpdateFeedTreeUnreadSuffixes();
            RefreshFeedItems();
            _status.Text = $"{_loadedFeedEntries.Count} entradas marcadas como leídas." +
                (_lastFeedLoadErrors.Count > 0 ? " Feeds con error: " + string.Join(" · ", _lastFeedLoadErrors) : "");
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar el estado de lectura local: " + ex.Message; }
    }

    private async Task FetchSelectedFullArticleAsync()
    {
        if (_fullArticleCancellation is { } active)
        {
            active.Cancel();
            _status.Text = "Cancelando la descarga del artículo…";
            return;
        }
        if (_items.SelectedItem is not FeedListItem item || string.IsNullOrWhiteSpace(item.Entry.Link)) return;
        using var cancellation = new CancellationTokenSource();
        _fullArticleCancellation = cancellation;
        _fullArticleEntryId = item.Entry.Id;
        var previewUpdated = false;
        var userCancelled = false;
        try
        {
            SetBusy(true, $"Descargando el artículo de «{item.Entry.SourceName}»…");
            _fullArticleButton.Content = "Cancelar descarga";
            _fullArticleButton.IsEnabled = true;
            _savePdfButton.IsEnabled = false;
            _summaryButton.IsEnabled = false;
            _translateButton.IsEnabled = false;
            var fetched = await new FullArticleFetcher(_feedHttp).FetchPageAsync(item.Entry.Link, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_items.SelectedItem is not FeedListItem current || current.Entry.Id != item.Entry.Id) return;
            var title = string.IsNullOrWhiteSpace(fetched.Title) ? item.Entry.Title : fetched.Title;
            var replacement = item.Entry.WithTitleAndContent(title, fetched.Html);
            _feedTranslations.Remove(item.Entry.Id);
            _loadedFeedEntries = _loadedFeedEntries.Select(e => e.Id == item.Entry.Id ? replacement : e).ToList();
            RefreshFeedItems();
            _items.SelectedItem = _items.Items.OfType<FeedListItem>().FirstOrDefault(e => e.Entry.Id == replacement.Id);
            await ShowSelectedPreviewAsync();
            previewUpdated = true;
            _status.Text = $"Artículo completo descargado y saneado: {title}. Solo queda en memoria.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            userCancelled = _items.SelectedItem is FeedListItem current && current.Entry.Id == item.Entry.Id;
        }
        catch (Exception ex) { _status.Text = "No se pudo descargar el artículo: " + ex.Message; }
        finally
        {
            if (ReferenceEquals(_fullArticleCancellation, cancellation))
            {
                _fullArticleCancellation = null;
                _fullArticleEntryId = null;
                _fullArticleButton.Content = "Descargar artículo completo";
            }
            if (IsVisible && !previewUpdated && _items.SelectedItem is FeedListItem) await ShowSelectedPreviewAsync();
            if (IsVisible && userCancelled) _status.Text = "Descarga del artículo cancelada.";
            SetBusy(false);
        }
    }

    private async Task SaveSelectedFeedPdfAsync()
    {
        if (_items.SelectedItem is not FeedListItem item) return;
        var article = _feedTranslations.TryGetValue(item.Entry.Id, out var translation) ? translation.Entry : item.Entry;
        if (string.IsNullOrWhiteSpace(article.ContentHtml)) return;
        var temporaryPdf = Path.Combine(_inboxDirectory, "." + Guid.NewGuid().ToString("N") + ".pdf.tmp");
        try
        {
            SetBusy(true, "Generando PDF del artículo…");
            _savePdfButton.IsEnabled = false;
            var safeHtml = FullArticleFetcher.Sanitize(article.ContentHtml, article.Link);
            var safeEntry = article.WithContent(safeHtml);
            var css = "body{font:11pt/1.55 -apple-system,BlinkMacSystemFont,Arial,sans-serif;color:#20242a}" +
                               "article{max-width:760px;margin:0 auto}h1{font-size:22pt;line-height:1.2}" +
                               "img{max-width:100%;height:auto}pre{white-space:pre-wrap;overflow-wrap:anywhere}" +
                               "a{color:#174ea6;overflow-wrap:anywhere}blockquote{border-left:3px solid #bbb;padding-left:1em;color:#555}" + GetFeedStylesCss();
            var html = ArticleHtmlBuilder.Build(safeEntry, css, ArticleHtmlBuilder.PreviewPolicy);
            await _pdfRenderer.RenderAsync(html, temporaryPdf, GetFeedPdfProfile(), CancellationToken.None);
            var destinationFolder = GetFeedPdfDirectory();
            var saved = MovePdfToFolder(temporaryPdf, ArticleHtmlBuilder.SuggestFileName(article), destinationFolder);
            _status.Text = (PathsEqual(destinationFolder, _inboxDirectory) ? "PDF guardado en el Inbox local: " : "PDF guardado: ") + saved;
        }
        catch (Exception ex) { _status.Text = "No se pudo generar el PDF: " + ex.Message; }
        finally
        {
            try { if (File.Exists(temporaryPdf)) File.Delete(temporaryPdf); } catch (IOException) { }
            SetBusy(false);
        }
    }

    private async Task SaveSelectedFeedFavoriteAsync()
    {
        if (_items.SelectedItem is not FeedListItem item) return;
        var article = _feedTranslations.TryGetValue(item.Entry.Id, out var translation) ? translation.Entry : item.Entry;
        if (string.IsNullOrWhiteSpace(article.ContentHtml)) return;
        var sanitized = FullArticleFetcher.Sanitize(article.ContentHtml, article.Link);
        var entry = article.WithContent(sanitized);
        var css = "body{font:16px/1.6 -apple-system,BlinkMacSystemFont,Arial,sans-serif;color:#20242a;margin:2em auto;padding:0 1em;max-width:800px}img{max-width:100%;height:auto}a{color:#174ea6}" + GetFeedStylesCss();
        var html = ArticleHtmlBuilder.Build(entry, css, ArticleHtmlBuilder.PreviewPolicy);
        var staging = Path.Combine(_inboxDirectory, ".favorite-" + Guid.NewGuid().ToString("N") + ".html.tmp");
        try
        {
            await File.WriteAllTextAsync(staging, html, new System.Text.UTF8Encoding(false));
            var destination = GetAvailableInboxPath(FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(entry)) + ".html", isDirectory: false);
            File.Move(staging, destination);
            MirrorGeneratedFile(destination);
            _status.Text = "Artículo favorito guardado en el Inbox local: " + Path.GetFileName(destination);
        }
        catch (Exception ex) { _status.Text = "No se pudo guardar el favorito: " + ex.Message; }
        finally { try { if (File.Exists(staging)) File.Delete(staging); } catch (IOException) { } }
    }

    private string MoveInboxPdf(string temporaryPath, string title)
        => MovePdfToFolder(temporaryPath, title, _inboxDirectory);

    private string MovePdfToFolder(string temporaryPath, string title, string destinationFolder)
    {
        if (!Directory.Exists(destinationFolder)) throw new DirectoryNotFoundException("La carpeta de salida no existe: " + destinationFolder);
        var baseName = FileNames.Sanitize(title);
        for (var index = 1; index < 10000; index++)
        {
            var suffix = index == 1 ? "" : $" ({index})";
            var destination = Path.Combine(destinationFolder, baseName + suffix + ".pdf");
            try
            {
                if (PathsEqual(Path.GetDirectoryName(temporaryPath)!, destinationFolder))
                {
                    File.Move(temporaryPath, destination);
                }
                else
                {
                    var staging = Path.Combine(destinationFolder, ".anaquel-pdf-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        File.Copy(temporaryPath, staging);
                        File.Move(staging, destination);
                    }
                    finally { try { if (File.Exists(staging)) File.Delete(staging); } catch (IOException) { } }
                }
                MirrorGeneratedFile(destination);
                return Path.GetFileName(destination);
            }
            catch (IOException) when (File.Exists(destination)) { }
        }
        throw new IOException("No se pudo asignar un nombre único al PDF.");
    }

    private string GetFeedPdfDirectory()
    {
        if (string.IsNullOrWhiteSpace(_config.FeedPdfDirectory)) return _inboxDirectory;
        var directory = Path.GetFullPath(_config.FeedPdfDirectory);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("La carpeta de salida de PDF de feeds ya no existe.");
        if (new DirectoryInfo(directory).LinkTarget is not null)
            throw new InvalidOperationException("La carpeta de salida de PDF no puede ser un enlace simbólico.");
        if (ContainsDirectorySymlink(directory, Path.GetPathRoot(directory)!))
            throw new InvalidOperationException("La ruta de salida de PDF no puede atravesar enlaces simbólicos.");
        return directory;
    }

    private string GetFeedSummaryDirectory()
    {
        if (string.IsNullOrWhiteSpace(_config.FeedSummaryDirectory)) return _inboxDirectory;
        var directory = Path.GetFullPath(_config.FeedSummaryDirectory);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("La carpeta de resúmenes de feeds ya no existe.");
        if (new DirectoryInfo(directory).LinkTarget is not null || ContainsDirectorySymlink(directory, Path.GetPathRoot(directory)!))
            throw new InvalidOperationException("La carpeta de resúmenes no puede atravesar enlaces simbólicos.");
        return directory;
    }

    private void OpenFeedLink(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https")) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(start);
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir el enlace en el navegador: " + ex.Message; }
    }

    private void NavigatePendingFeedHtml()
    {
        if (_feedWebViewPendingHtml is not { } html) return;
        if (_feedWebView?.AdapterInfo is null)
        {
            MacAppLog.Info("Feed WebView is awaiting adapter information.");
            return;
        }
        _feedWebViewPendingHtml = null;
        try { _feedWebView.NavigateToString(html); }
        catch (Exception ex)
        {
            MacAppLog.Error("Could not navigate the feed WebView: " + ex);
            if (_items.SelectedItem is FeedListItem activeFeed && ReferenceEquals(_previewHost.Content, _feedWebView))
            {
                _previewHost.Content = FeedArticleReaderView.Build(
                    _feedTranslations.TryGetValue(activeFeed.Entry.Id, out var activeTranslation)
                        ? activeTranslation.Entry
                        : activeFeed.Entry);
                _status.Text = "No se pudo mostrar este artículo en WebKit; se muestra la vista accesible.";
            }
        }
    }

    private async Task InstallFeedPreviewKeyBridgeAsync(Avalonia.Controls.NativeWebView webView)
    {
        try { await webView.InvokeScript(FeedPreviewKeyBridge.InstallScript); }
        catch (Exception ex)
        {
            MacAppLog.Error("Could not install feed preview keyboard bridge: " + ex);
            if (ReferenceEquals(_feedWebView, webView) && ReferenceEquals(_previewHost.Content, webView))
                _status.Text = "El artículo se muestra, pero sus atajos de teclado no están disponibles. " + ex.Message;
        }
    }

    private async Task ToggleSelectedFeedImagesAsync()
    {
        if (_items.SelectedItem is not FeedListItem) return;
        _feedImagesEnabled = !_feedImagesEnabled;
        var label = _feedImagesEnabled ? "Desactivar imágenes externas" : "Cargar imágenes externas";
        if (_feedImagesMenuItem is not null) _feedImagesMenuItem.Header = label;
        await ShowSelectedPreviewAsync();
    }

    private void OpenSelectedFeedLink()
    {
        if (_items.SelectedItem is not FeedListItem item || !Uri.TryCreate(item.Entry.Link, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            start.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(start);
            _status.Text = "Artículo abierto en el navegador predeterminado.";
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir el enlace: " + ex.Message; }
    }

    internal static bool IsFeedShortcutAvailableWithoutSelection(Key key, bool shifted) =>
        key == Key.R || key == Key.A && shifted;

    private async Task<bool> HandleFeedShortcutAsync(Key key, bool shifted)
    {
        if (_tree.SelectedItem is not TreeViewItem { Tag: FeedTag }) return false;
        if (IsFeedShortcutAvailableWithoutSelection(key, shifted))
        {
            if (key == Key.R) await RefreshSelectedFeedAsync();
            else MarkCurrentFeedRead();
            return true;
        }
        if (_items.SelectedItem is not FeedListItem) return false;
        switch (key)
        {
            case Key.J: ReadAndMoveFeedSelection(); return true;
            case Key.K: MoveFeedSelection(-1); return true;
            case Key.G: MoveFeedSelection(shifted ? int.MaxValue : int.MinValue); return true;
            case Key.Space: await PageDownFeedPreviewAsync(); return true;
            case Key.W: await FetchSelectedFullArticleAsync(); return true;
            case Key.F: await SaveSelectedFeedFavoriteAsync(); return true;
            case Key.P: await SaveSelectedFeedPdfAsync(); return true;
            case Key.M: ToggleSelectedReadState(); return true;
            case Key.O: OpenSelectedFeedLink(); return true;
            case Key.S: await SummarizeSelectedEntryAsync(); return true;
            case Key.T: await TranslateSelectedEntryAsync(); return true;
            case Key.R: await RefreshSelectedFeedAsync(); return true;
            default: return false;
        }
    }

    /// <summary>
    /// The keys of a feed, as in Anaquel for Windows (J, K, G, ⇧G, Espacio, W, F, P, M, ⇧A, O, S, T, R), caught before the list: the list would take a
    /// letter for its search by name (W jumped to the first entry starting with W) and Space for its selection. The key is marked as handled at once,
    /// before the command, which may wait.
    /// </summary>
    private void OnFeedShortcutTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Handled || IsTextInputFocused(e.Source) || !IsFeedShortcutSource(e.Source) || !IsFeedShortcutModifiers(e.KeyModifiers)) return;
        var shifted = e.KeyModifiers == KeyModifiers.Shift;
        if (!CanHandleFeedShortcut(e.Key, shifted)) return;
        e.Handled = true;
        _ = RunFeedShortcutAsync(e.Key, shifted);
    }

    private bool IsShowingFeed => _tree.SelectedItem is TreeViewItem { Tag: FeedTag };

    private bool CanHandleFeedShortcut(Key key, bool shifted)
    {
        if (!IsShowingFeed) return false;
        if (IsFeedShortcutAvailableWithoutSelection(key, shifted)) return true;
        if (shifted && key != Key.G) return false;
        return _items.SelectedItem is FeedListItem && key is Key.J or Key.K or Key.G or Key.Space or Key.W or Key.F or Key.P or Key.M or
            Key.O or Key.S or Key.T or Key.R;
    }

    private async Task RunFeedShortcutAsync(Key key, bool shifted)
    {
        try { await HandleFeedShortcutAsync(key, shifted); }
        catch (Exception ex)
        {
            MacAppLog.Error("Feed keyboard command failed: " + ex);
            _status.Text = "No se pudo completar el atajo del feed: " + ex.Message;
        }
    }

    private async Task HandleFeedWebMessageAsync(string? message)
    {
        if (!FeedPreviewKeyBridge.TryResolveMessage(message, out var key, out var shifted)) return;
        try { await HandleFeedShortcutAsync(key, shifted); }
        catch (Exception ex)
        {
            MacAppLog.Error("Feed preview keyboard command failed: " + ex);
            _status.Text = "No se pudo completar el atajo del artículo: " + ex.Message;
        }
    }

    private static bool IsFeedShortcutSource(object? source) =>
        source is not TextBox && source is not ComboBox { IsEditable: true };

    private string GetFeedExtraCss() => FeedCssService.Load(_config.FeedCustomCss, _dataDirectory, _machineSettings.SharedFolder);

    private string GetFeedStylesCss() => FeedCssService.Load(GetFeedPdfProfile().CssFile, _dataDirectory, _machineSettings.SharedFolder) + "\n" + GetFeedExtraCss();

    private static PdfProfile GetFeedPdfProfile(string? name = null)
    {
        var profiles = PdfProfile.Defaults();
        return profiles.FirstOrDefault(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase)) ?? profiles[0];
    }

    private void SetFeedPdfProfile(string name)
    {
        if (!PdfProfile.Defaults().Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase))) return;
        var previous = _config.FeedProfile;
        _config.FeedProfile = name;
        try
        {
            SaveConfig();
            if (_feedPdfProfileMenu is not null) _feedPdfProfileMenu.Header = "Perfil PDF: " + GetFeedPdfProfile(_config.FeedProfile).Name;
            _status.Text = "Perfil PDF de feeds: " + _config.FeedProfile + (_sharedWriteFailed ? " (guardado solo localmente; falló la copia compartida)." : ".");
        }
        catch (Exception ex)
        {
            _config.FeedProfile = previous;
            _status.Text = "No se pudo guardar el perfil PDF: " + ex.Message;
        }
    }

    private async Task ConfigureFeedStyleAsync()
    {
        var folder = FeedCssService.CustomFolder(_dataDirectory, _machineSettings.SharedFolder);
        var folderError = MacWritableFolderPolicy.ValidateOutput(folder);
        if (folderError is not null) { _status.Text = "No se puede usar la carpeta CSS: " + folderError; return; }
        var selected = await new FeedStyleDialog(FeedCssService.List(_dataDirectory, _machineSettings.SharedFolder),
            string.IsNullOrWhiteSpace(_config.FeedCustomCss) ? FeedCssService.None : _config.FeedCustomCss, folder)
            .ShowDialog<string?>(this);
        if (selected is null) return;
        var previous = _config.FeedCustomCss;
        _config.FeedCustomCss = selected == FeedCssService.None ? "" : selected;
        try
        {
            SaveConfig();
            _status.Text = string.IsNullOrWhiteSpace(_config.FeedCustomCss)
                ? "Se desactivó el estilo CSS adicional de feeds."
                : "Estilo CSS adicional de feeds: " + _config.FeedCustomCss + (_sharedWriteFailed ? " (guardado solo localmente; falló la copia compartida)." : ".");
        }
        catch (Exception ex)
        {
            _config.FeedCustomCss = previous;
            _status.Text = "No se pudo guardar el estilo de feeds: " + ex.Message;
        }
    }
}
