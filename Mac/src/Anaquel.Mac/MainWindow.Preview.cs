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
    private static bool IsInlineWebViewDocument(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp &&
        uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
        uri.Port == 12345 && uri.AbsolutePath == "/";

    private Avalonia.Controls.NativeWebView GetLocalHtmlPreviewWebView()
    {
        if (_localHtmlWebView is not null) return _localHtmlWebView;
        var webView = new Avalonia.Controls.NativeWebView();
        webView.AdapterCreated += (_, _) =>
        {
            MacAppLog.Info("Local HTML WebView adapter created.");
            Dispatcher.UIThread.Post(NavigatePendingLocalHtml);
        };
        webView.NavigationCompleted += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _previewFind.DocumentChanged(); // mark the term in the new page too
            _ = InstallPreviewPageScriptsAsync(webView);
        });
        webView.WebMessageReceived += (_, args) =>
        {
            var message = args.Body;
            Dispatcher.UIThread.Post(() => HandleMarkdownPositionMessage(message));
        };
        webView.NavigationStarted += (_, args) =>
        {
            var request = args.Request;
            if (request is null || !IsInlineWebViewDocument(request))
            {
                args.Cancel = true;
                if (request is { Scheme: "http" or "https" }) OpenFeedLink(request);
                else if (request is { Scheme: "scrinium" }) _ = OpenDocLinkAsync(request.OriginalString); // a link to a document written in a note
            }
        };
        _localHtmlWebView = webView;
        return webView;
    }

    private void NavigatePendingLocalHtml()
    {
        if (_localHtmlWebViewPendingHtml is not { } html) return;
        if (_localHtmlWebView?.AdapterInfo is null)
        {
            MacAppLog.Info("Local HTML WebView is awaiting adapter information.");
            return;
        }
        _localHtmlWebViewPendingHtml = null;
        try { _localHtmlWebView.NavigateToString(html); }
        catch (Exception ex) { MacAppLog.Error("Could not navigate the local HTML WebView: " + ex); }
    }

    /// <summary>What the «Buscar» box of the preview searches: the text of a file or result, or a safe HTML page. Feeds, pictures and messages are not documents.</summary>
    private object? PreviewFindTarget() => _previewHost.Content switch
    {
        TextBox text when ReferenceEquals(text, _preview) && _items.SelectedItem is SearchHit or FileEntry { IsDirectory: false } => text,
        TextBox editor when ReferenceEquals(editor, _inlineEditor) => editor,
        Avalonia.Controls.NativeWebView page when ReferenceEquals(page, _localHtmlWebView) => page,
        _ => null,
    };

    private bool IsInPreviewPanel(object? source) =>
        source is Avalonia.Visual visual && _previewPanel is not null &&
        (ReferenceEquals(visual, _previewPanel) || visual.GetVisualAncestors().Contains(_previewPanel));

    private async Task ShowSelectedPreviewAsync()
    {
        if (await KeepInlineEditorForSelectionAsync()) { UpdateInlineEditBar(); return; }
        try { await ShowSelectedPreviewCoreAsync(); }
        finally { UpdateInlineEditBar(); }
    }

    private async Task ShowSelectedPreviewCoreAsync()
    {
        RefreshSimilar(_items.SelectedItem is FileEntry { IsDirectory: false } selectedFile && GetSelectedCopyPaths().Count == 1 ? selectedFile.FullPath : null);
        SetPreviewMatches(null);
        _imagePreviewBitmap?.Dispose();
        _imagePreviewBitmap = null;
        FlushMarkdownPosition(); // the note that was shown keeps its place
        _previewHost.Content = _preview;
        _officePreviewCancellation?.Cancel();
        _imagePreviewCancellation?.Cancel();
        var version = Interlocked.Increment(ref _previewVersion);
        if (_editInboxOfficeContextItem is not null) _editInboxOfficeContextItem.IsEnabled = false;
        if (_askDocumentsMenuItem is not null)
            _askDocumentsMenuItem.IsEnabled = _items.ItemsSource is IEnumerable<SearchHit> searchHits && searchHits.Any();
        if (_items.SelectedItem is FeedListItem feedItem)
        {
            _ocrTextButton.IsEnabled = false;
            _ocrPdfButton.IsEnabled = false;
            _revealButton.IsEnabled = false;
            _copyToInboxButton.IsEnabled = false;
            _moveToInboxButton.IsEnabled = false;
            _copyToFolderButton.IsEnabled = false;
            _moveToFolderButton.IsEnabled = false;
            _editInboxNoteButton.IsEnabled = false;
            _markReadButton.IsEnabled = true;
            _fullArticleButton.IsEnabled = !string.IsNullOrWhiteSpace(feedItem.Entry.Link);
            var renderedEntry = _feedTranslations.TryGetValue(feedItem.Entry.Id, out var translation)
                ? translation.Entry
                : feedItem.Entry;
            _savePdfButton.IsEnabled = !string.IsNullOrWhiteSpace(renderedEntry.ContentHtml);
            _summaryButton.IsEnabled = true;
            _translateButton.Content = _feedTranslationCancellation is not null
                ? "Cancelar traducción"
                : translation is not null ? "Ver el original" : "Traducir al español";
            _translateButton.IsEnabled = true;
            _markReadButton.Content = feedItem.IsRead ? "Marcar como no leída" : "Marcar como leída";
            var entry = feedItem.Entry;
            var feedImagesConsentEntryKey = string.Join("\0", entry.SourceName, entry.Id, entry.Link);
            if (!string.Equals(_feedImagesConsentEntryKey, feedImagesConsentEntryKey, StringComparison.Ordinal))
            {
                _feedImagesConsentEntryKey = feedImagesConsentEntryKey;
                // Images load by default, as in Anaquel for Windows and DeskPanel; the menu turns them off for this article
                _feedImagesEnabled = true;
            }
            if (_feedImagesMenuItem is not null)
            {
                _feedImagesMenuItem.Header = _feedImagesEnabled ? "Desactivar imágenes externas" : "Cargar imágenes externas";
                _feedImagesMenuItem.IsEnabled = true;
            }
            var body = FeedSummaryPrompt.ToPlainText(renderedEntry.ContentHtml);
            _preview.Text = $"{renderedEntry.Title}\n\n{renderedEntry.SourceName}" +
                (string.IsNullOrWhiteSpace(renderedEntry.Author) ? "" : $" · {renderedEntry.Author}") +
                (renderedEntry.Published.HasValue ? $"\n{renderedEntry.Published.Value.ToLocalTime():f}" : "") +
                (string.IsNullOrWhiteSpace(renderedEntry.Link) ? "" : $"\n{renderedEntry.Link}") + "\n\n" + body;
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    if (_feedWebView is null)
                    {
                        _feedWebView = new Avalonia.Controls.NativeWebView();
                        _feedWebView.AdapterCreated += (_, _) =>
                        {
                            MacAppLog.Info("Feed WebView adapter created.");
                            Dispatcher.UIThread.Post(NavigatePendingFeedHtml);
                        };
                        _feedWebView.WebMessageReceived += (_, args) =>
                        {
                            var message = args.Body;
                            Dispatcher.UIThread.Post(() => _ = HandleFeedWebMessageAsync(message));
                        };
                        _feedWebView.NavigationStarted += (_, args) =>
                        {
                            var request = args.Request;
                            MacAppLog.Info($"Feed WebView navigation started: {request}.");
                            if (request is null || !IsInlineWebViewDocument(request))
                            {
                                args.Cancel = true;
                                if (request is { Scheme: "http" or "https" }) OpenFeedLink(request);
                            }
                        };
                        _feedWebView.NavigationCompleted += (_, args) =>
                        {
                            MacAppLog.Info($"Feed WebView navigation completed: success={args.IsSuccess}; request={args.Request}.");
                            if (args.IsSuccess)
                            {
                                _ = InstallFeedPreviewKeyBridgeAsync(_feedWebView);
                                return;
                            }
                            if (_items.SelectedItem is not FeedListItem activeFeed ||
                                !ReferenceEquals(_previewHost.Content, _feedWebView)) return;
                            _previewHost.Content = FeedArticleReaderView.Build(
                                _feedTranslations.TryGetValue(activeFeed.Entry.Id, out var activeTranslation)
                                    ? activeTranslation.Entry
                                    : activeFeed.Entry);
                            _status.Text = "WebKit no pudo mostrar este artículo; se muestra la vista accesible.";
                        };
                    }
                    _feedWebViewPendingHtml = FeedArticleHtmlService.Build(renderedEntry, GetFeedStylesCss(), _feedImagesEnabled);
                    _previewHost.Content = _feedWebView;
                    NavigatePendingFeedHtml();
                }
                else _previewHost.Content = FeedArticleReaderView.Build(renderedEntry);
            }
            catch (Exception ex)
            {
                _previewHost.Content = FeedArticleReaderView.Build(renderedEntry);
                _status.Text = "No se pudo mostrar el artículo HTML nativo; se conserva la vista accesible. " + ex.Message;
            }
            return;
        }
        _previewHost.Content = _preview;
        if (_feedImagesMenuItem is not null)
        {
            _feedImagesMenuItem.Header = "Cargar imágenes externas";
            _feedImagesMenuItem.IsEnabled = false;
        }
        _markReadButton.IsEnabled = false;
        _fullArticleButton.IsEnabled = false;
        _savePdfButton.IsEnabled = false;
        _summaryButton.IsEnabled = false;
        _translateButton.IsEnabled = false;
        if (_editInboxOfficeContextItem is not null)
            _editInboxOfficeContextItem.IsEnabled = GetSelectedFilePath() is { } officePath &&
                GetSelectedCopyPaths().Count == 1 && InboxOfficeEditor.ValidatePath(officePath, _inboxDirectory) is null;
        _revealButton.IsEnabled = CanRevealSelectedEntries(GetSelectedCopyPaths(), path => File.Exists(path) || Directory.Exists(path));
        _openButton.IsEnabled = _items.SelectedItem is FileEntry fileEntry &&
                                (fileEntry.IsDirectory ? Directory.Exists(fileEntry.FullPath) : File.Exists(fileEntry.FullPath)) ||
                                _items.SelectedItem is SearchHit searchHit && File.Exists(searchHit.FullPath);
        _organizePdfPagesButton.IsEnabled = GetSelectedFilePath() is { } selectedPath && File.Exists(selectedPath) &&
            string.Equals(Path.GetExtension(selectedPath), ".pdf", StringComparison.OrdinalIgnoreCase);
        var selectedPaths = GetSelectedCopyPaths();
        _runRulesButton.IsEnabled = selectedPaths.Any(File.Exists);
        _combinePdfButton.IsEnabled = selectedPaths.Where(File.Exists)
            .Count(path => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) >= 2;
        var selectedFiles = selectedPaths.Where(File.Exists).ToArray();
        _ocrTextButton.IsEnabled = selectedFiles.Length > 0 && selectedFiles.All(MacVisionOcrProvider.SupportsPath);
        var selectedDirectories = selectedPaths.Where(Directory.Exists).ToArray();
        var canUseCurrentScanFolder = ShouldUseCurrentFolderForOcrPdf(
            _items.ItemsSource is IEnumerable<FileEntry>, selectedPaths.Count, _currentFolderPath,
            path => CanNavigateToFolder(path, _currentDefinition));
        _ocrPdfButton.IsEnabled = (selectedFiles.Length > 0 && selectedFiles.Length == selectedPaths.Count && selectedFiles.All(MacVisionOcrProvider.SupportsPath)) ||
                                  (selectedDirectories.Length == 1 && selectedPaths.Count == 1) || canUseCurrentScanFolder;
        _copyToInboxButton.IsEnabled = selectedPaths.Count > 0 && selectedPaths.All(path =>
            _config.Bases.Any(baseDefinition => IsWithinRoot(path, baseDefinition.BaseRoot)));
        _moveToInboxButton.IsEnabled = _copyToInboxButton.IsEnabled;
        var canTransfer = selectedPaths.Count > 0 && selectedPaths.All(CanTransferPath);
        _copyToFolderButton.IsEnabled = canTransfer;
        _moveToFolderButton.IsEnabled = canTransfer;
        var editableInboxPath = GetSelectedFilePath();
        var selectedRtf = editableInboxPath is not null && string.Equals(Path.GetExtension(editableInboxPath), ".rtf", StringComparison.OrdinalIgnoreCase);
        var selectedHtml = editableInboxPath is not null && IsHtmlSourceFile(editableInboxPath);
        _editInboxNoteButton.Content = selectedRtf ? "Editar RTF en TextEdit…" : selectedHtml ? "Editar fuente HTML" : "Editar texto";
        _editInboxNoteButton.IsEnabled = editableInboxPath is { } notePath && (IsEditableInboxTextFile(notePath) || selectedRtf) &&
            IsWithinRoot(notePath, _inboxDirectory) && File.Exists(notePath) && new FileInfo(notePath).Length <= 5L * 1024 * 1024;
        if (_items.SelectedItem is SearchHit hit)
        {
            if (!File.Exists(hit.FullPath))
            {
                _preview.Text = "Este resultado ya no está en esa ruta. Actualiza el índice para buscar su ubicación actual.";
                SetPreviewMatches(null);
                return;
            }
            if (string.Equals(Path.GetExtension(hit.FullPath), ".pdf", StringComparison.OrdinalIgnoreCase) && CanCopyManagedSource(hit.FullPath) &&
                await TryShowPdfPreviewAsync(hit.FullPath, PdfPreviewSearchQuery.FromSearchHit(hit, _lastSearchTerms), version))
                return;
            var target = _lastTargets.FirstOrDefault(t => t.IndexName == hit.IndexName &&
                PathsEqual(hit.FullPath, Path.Combine(t.ResolvedBaseRoot, hit.RelativePath.Replace('/', Path.DirectorySeparatorChar))));
            if (target is null) { ShowSearchHitPreview(hit.Snippet); return; }

            try
            {
                var definition = GetSearchIndexDefinitions().FirstOrDefault(item => string.Equals(item.Name, target.IndexName, StringComparison.OrdinalIgnoreCase));
                var content = definition is null ? null : (await ReadIndexedDocumentAsync(definition, hit.FullPath, CancellationToken.None)).Content;
                if (version != Volatile.Read(ref _previewVersion)) return;
                ShowSearchHitPreview(content ?? hit.Snippet);
            }
            catch (Exception ex) { if (version == Volatile.Read(ref _previewVersion)) { _preview.Text = "No se pudo leer la vista previa: " + ex.Message; SetPreviewMatches(null); } }
            return;
        }

        var previewEntry = _items.SelectedItem as FileEntry;
        if (_items.SelectedItem is DevonthinkItem record)
        {
            // A DEVONthink document is shown from its file, read only, like any other; groups and records without a file only say what they are
            if (record.IsGroup)
            {
                _preview.Text = $"Grupo de DEVONthink «{record.Name}». Doble clic para ver su contenido.";
                SetPreviewMatches(null);
                return;
            }
            _preview.Text = $"Leyendo «{record.Name}» de DEVONthink…";
            previewEntry = await DevonthinkPreviewEntryAsync(record);
            if (version != Volatile.Read(ref _previewVersion)) return;
            if (previewEntry is null)
            {
                _preview.Text = $"«{record.Name}» ({record.Kind}) no tiene un fichero que mostrar aquí. Doble clic para abrirlo en DEVONthink.";
                SetPreviewMatches(null);
                return;
            }
        }
        if (previewEntry is not { IsDirectory: false } file)
        {
            _preview.Text = "Selecciona un fichero para previsualizar su texto.";
            SetPreviewMatches(null);
            return;
        }

        var rootDefinition = GetSearchIndexDefinitions().Where(definition => IsWithinRoot(file.FullPath, definition.BaseRoot))
            .OrderByDescending(definition => Path.GetFullPath(definition.BaseRoot).Length).FirstOrDefault();
        var canReadSource = rootDefinition is null || await CanReadCloudSourceAsync(rootDefinition, file.FullPath, CancellationToken.None);
        var cachedCloudText = !canReadSource && rootDefinition is not null
            ? await Task.Run(() => IndexContentReader.TryGetStoredContent(GetIndexDirectory(rootDefinition), rootDefinition.BaseRoot, file.FullPath))
            : null;

        if (string.Equals(Path.GetExtension(file.FullPath), ".pdf", StringComparison.OrdinalIgnoreCase) && canReadSource &&
            CanCopyManagedSource(file.FullPath) && await TryShowPdfPreviewAsync(file.FullPath, null, version))
            return;

        if (OperatingSystem.IsMacOS() && IsMarkdownFile(file.FullPath) && file.Size <= 5L * 1024 * 1024)
        {
            // Rendered, as Anaquel for Windows shows it: Markdig without raw HTML, sanitized, no scripts (the page's own policy), the CSS of this Mac
            try
            {
                if (!canReadSource)
                {
                    _preview.Text = cachedCloudText ?? "Este elemento está solo en la nube y no hay texto guardado en el índice. Autoriza su lectura en los ajustes de la base.";
                    return;
                }
                var markdown = await ReadManagedSourceTextWithPolicyAsync(file.FullPath);
                if (version != Volatile.Read(ref _previewVersion)) return;
                var html = await MarkdownPreviewPageAsync(file.FullPath, markdown, Path.GetFileNameWithoutExtension(file.Name));
                if (version != Volatile.Read(ref _previewVersion)) return;
                var webView = GetLocalHtmlPreviewWebView();
                _localHtmlWebViewPendingHtml = html;
                _previewHost.Content = webView;
                NavigatePendingLocalHtml();
                _status.Text = $"Vista Markdown de {file.Name}. El original solo se leyó.";
            }
            catch (Exception ex)
            {
                if (version == Volatile.Read(ref _previewVersion)) _preview.Text = "No se pudo preparar la vista Markdown: " + ex.Message;
            }
            return;
        }

        if (OperatingSystem.IsMacOS() && file.FullPath.EndsWith(".epub", StringComparison.OrdinalIgnoreCase))
        {
            // The book with its format, as one scrolling page (Anaquel 1.10.0); scripts and anything from outside the book are kept out
            try
            {
                if (!canReadSource || !CanCopyManagedSource(file.FullPath))
                {
                    _preview.Text = cachedCloudText ?? "Este elemento está solo en la nube y no hay texto guardado en el índice. Autoriza su lectura en los ajustes de la base.";
                    _status.Text = "No se abrió el ePub: la base no autoriza la lectura cloud.";
                    return;
                }
                SetBusy(true, "Preparando el libro…");
                var book = await Task.Run(() => MacEpubPage.Build(file.FullPath, Path.GetFileNameWithoutExtension(file.Name)));
                if (version != Volatile.Read(ref _previewVersion)) return;
                var webView = GetLocalHtmlPreviewWebView();
                _localHtmlWebViewPendingHtml = book.Html;
                _previewHost.Content = webView;
                NavigatePendingLocalHtml();
                _status.Text = $"«{book.Title}»: {book.Chapters} capítulos." +
                    (book.ImagesOmitted ? " Algunas imágenes no caben en la vista y se muestran como texto." : "") + " El original solo se leyó.";
            }
            catch (Exception ex)
            {
                // A damaged book still shows its text
                MacAppLog.Warn("Vista ePub: " + ex.Message);
                if (version == Volatile.Read(ref _previewVersion))
                {
                    _previewHost.Content = _preview;
                    _preview.Text = cachedCloudText ?? "No se pudo mostrar el libro con formato: " + ex.Message;
                }
            }
            finally { SetBusy(false); }
            return;
        }

        if (OperatingSystem.IsMacOS() && IsHtmlSourceFile(file.FullPath))
        {
            try
            {
                if (!canReadSource)
                {
                    _preview.Text = cachedCloudText ?? "Este elemento está solo en la nube y no hay texto guardado en el índice. Autoriza su lectura en los ajustes de la base.";
                    _status.Text = "No se abrió la fuente HTML: la base no autoriza la lectura cloud.";
                    return;
                }
                SetBusy(true, "Preparando vista HTML segura…");
                var html = await Task.Run(() => MacHtmlDocumentService.BuildSafeHtmlWithReadPolicy(file.FullPath, CanCopyManagedSource, _feedImagesEnabled));
                if (version != Volatile.Read(ref _previewVersion)) return;
                var webView = GetLocalHtmlPreviewWebView();
                _localHtmlWebViewPendingHtml = html;
                _previewHost.Content = webView;
                NavigatePendingLocalHtml();
                _status.Text = $"Vista HTML segura de {file.Name}. Scripts bloqueados" + (_feedImagesEnabled ? ", imágenes de la web cargadas" : " e imágenes externas desactivadas") + "; el original solo se leyó.";
            }
            catch (Exception ex)
            {
                if (version == Volatile.Read(ref _previewVersion))
                    _preview.Text = "No se pudo preparar la vista HTML segura: " + ex.Message;
            }
            finally { SetBusy(false); }
            return;
        }

        if (MacImagePreviewService.SupportsPath(file.FullPath))
        {
            if (!canReadSource)
            {
                _preview.Text = cachedCloudText ?? "Este elemento está solo en la nube y no hay texto guardado en el índice. Autoriza su lectura en los ajustes de la base.";
                _status.Text = "No se abrió la imagen: la base no autoriza la lectura cloud.";
                return;
            }
            var imageCancellation = new CancellationTokenSource();
            _imagePreviewCancellation = imageCancellation;
            try
            {
                SetBusy(true, "Cargando vista previa de imagen…");
                var bitmap = await Task.Run(() => MacImagePreviewService.LoadWithReadPolicy(file.FullPath,
                    Path.Combine(_dataDirectory, "Temp", "ImagePreview"), imageCancellation.Token, CanCopyManagedSource), imageCancellation.Token);
                if (version != Volatile.Read(ref _previewVersion)) { bitmap.Dispose(); return; }
                _imagePreviewBitmap = bitmap;
                _previewHost.Content = new Avalonia.Controls.Image
                {
                    Source = bitmap,
                    Stretch = Avalonia.Media.Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Margin = new Avalonia.Thickness(8),
                };
                _status.Text = $"Vista previa de imagen: {file.Name}. El original solo se leyó.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (version == Volatile.Read(ref _previewVersion)) _preview.Text = "No se pudo previsualizar la imagen: " + ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_imagePreviewCancellation, imageCancellation)) _imagePreviewCancellation = null;
                imageCancellation.Dispose();
                if (version == Volatile.Read(ref _previewVersion)) SetBusy(false);
            }
            return;
        }

        try
        {
            SetBusy(true, "Leyendo vista previa…");
            // No cap on the size of the file, as in Anaquel for Windows: what is shown is bounded by «Vista previa» in Límites de extracción
            var length = new FileInfo(file.FullPath).Length;

            string content;
            if (rootDefinition is not null)
            {
                var read = canReadSource
                    ? await ReadIndexedDocumentAsync(rootDefinition, file.FullPath, CancellationToken.None)
                    : (Content: cachedCloudText, MayReadSource: false);
                content = read.Content ?? "";
                if (string.IsNullOrWhiteSpace(content) && read.MayReadSource)
                    content = await Task.Run(() => ReadManagedSourceWithPolicy(file.FullPath, () =>
                    {
                        if (_extractors.TryGet(Path.GetExtension(file.FullPath), out var extractor)) return extractor.ExtractFile(file.FullPath);
                        if (length <= 2L * 1024 * 1024 && IsTextFile(file.FullPath)) return File.ReadAllText(file.FullPath);
                        return "No hay un extractor de texto disponible para este tipo de fichero.";
                    }));
                if (string.IsNullOrWhiteSpace(content) && !read.MayReadSource)
                    content = "Este elemento está solo en la nube y no hay texto guardado en el índice. Autoriza su lectura en los ajustes de la base para descargarlo.";
            }
            else
                content = await Task.Run(() => ReadManagedSourceWithPolicy(file.FullPath, () =>
                {
                    if (_extractors.TryGet(Path.GetExtension(file.FullPath), out var extractor)) return extractor.ExtractFile(file.FullPath);
                    if (length <= 2L * 1024 * 1024 && IsTextFile(file.FullPath)) return File.ReadAllText(file.FullPath);
                    return "No hay un extractor de texto disponible para este tipo de fichero.";
                }));
            if (version != Volatile.Read(ref _previewVersion)) return;
            var previewText = string.IsNullOrWhiteSpace(content) ? "El fichero no contiene texto extraíble." : content;
            _preview.Text = LimitPreviewText(previewText);
            SetPreviewMatches(null);
            _status.Text = $"Vista previa de {file.Name}. El original solo se leyó.";
        }
        catch (Exception ex) { if (version == Volatile.Read(ref _previewVersion)) _preview.Text = "No se pudo previsualizar el fichero: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private static string LimitPreviewText(string text)
    {
        var maximum = ExtractionLimits.PreviewChars;
        return text.Length <= maximum
            ? text
            : text[..maximum] + "\n\n[Vista previa truncada según el límite configurado.]";
    }

    private void PreviewSelectedInQuickLook()
    {
        var path = GetSelectedFilePath();
        if (path is null || !File.Exists(path)) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/qlmanage") { UseShellExecute = false };
            start.ArgumentList.Add("-p");
            start.ArgumentList.Add(path);
            Process.Start(start);
            _status.Text = "Vista rápida abierta en macOS. El documento original no se ha modificado.";
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir Vista rápida: " + ex.Message; }
    }

    private async Task PreviewSelectedPdfAsync()
    {
        var path = GetSelectedFilePath();
        if (path is null || !string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            _status.Text = "Selecciona un archivo PDF para abrir la vista integrada.";
            return;
        }
        await PreviewPdfPathAsync(path, PdfPreviewSearchQuery.FromSearchHit(_items.SelectedItem as SearchHit, _lastSearchTerms));
    }

    private Task PreviewPdfPathAsync(string path, string? initialSearchQuery, int initialPage = 1) =>
        OpenPdfAnnotatorAsync(path, initialPage, initialSearchQuery);

    private async Task PreviewSelectedMarkdownAsync()
    {
        var path = GetSelectedFilePath();
        var extension = path is null ? "" : Path.GetExtension(path);
        if (path is null || !(string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase)))
        {
            _status.Text = "Selecciona un fichero .md o .markdown para abrir la vista enriquecida.";
            return;
        }
        try
        {
            if (!await CanReadManagedSourceAsync(path)) return;
            var info = new FileInfo(path);
            if (info.Length > 5L * 1024 * 1024)
            {
                _status.Text = "El fichero supera 5 MB; no se abre la vista Markdown para mantener la aplicación ágil.";
                return;
            }
            var markdown = await ReadManagedSourceTextWithPolicyAsync(path);
            await new MarkdownPreviewWindow(Path.GetFileName(path), markdown).ShowDialog(this);
        }
        catch (Exception ex) { _status.Text = "No se pudo abrir la vista Markdown: " + ex.Message; }
    }

    private async Task PreviewSelectedOfficeAsync()
    {
        var path = GetSelectedFilePath();
        var extension = path is null ? "" : Path.GetExtension(path);
        if (path is null || !new[] { ".rtf", ".doc", ".dot", ".docx", ".odt", ".xlsx", ".pptx", ".xls", ".xlt", ".ppt", ".pps", ".pot" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            _status.Text = "Selecciona un documento de Office compatible para abrir la vista enriquecida.";
            return;
        }
        var temporaryPdf = Path.Combine(_dataDirectory, "Temp", "office-preview-" + Guid.NewGuid().ToString("N") + ".pdf");
        using var cancellation = new CancellationTokenSource();
        _officePreviewCancellation = cancellation;
        try
        {
            if (!await CanReadManagedSourceAsync(path)) return;
            SetBusy(true, "Convirtiendo el documento para vista previa…");
            var html = await OfficePreviewService.ConvertToSafeHtmlWithReadPolicyAsync(path, cancellation.Token, _dataDirectory, CanCopyManagedSource);
            await _pdfRenderer.RenderAsync(html, temporaryPdf, PdfProfile.Defaults()[0], cancellation.Token);
            var info = await Task.Run(() => PdfPages.Inspect(temporaryPdf));
            if (info.PageCount < 1) throw new InvalidDataException("La conversión no produjo páginas para la vista previa.");
            SetBusy(false);
            await new PdfPreviewWindow(temporaryPdf, info.PageCount, _ocrProvider, _inboxDirectory, null, _config.PdfAnnotations.Copy()).ShowDialog(this);
            _status.Text = "Vista cerrada. El documento original solo se leyó.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { _status.Text = "Vista previa cancelada al cambiar de selección o cerrar Anaquel."; }
        catch (Exception ex) { _status.Text = "No se pudo abrir la vista del documento: " + ex.Message; }
        finally
        {
            try { if (File.Exists(temporaryPdf)) File.Delete(temporaryPdf); } catch (IOException) { }
            if (ReferenceEquals(_officePreviewCancellation, cancellation))
            {
                _officePreviewCancellation = null;
                SetBusy(false);
            }
        }
    }
}
