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
using Scrinium.Ocr;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Anaquel.Mac;

internal sealed partial class MainWindow
{
    private static Border CreateSecondaryAccentRule()
    {
        var border = new Border { Height = 2, BorderThickness = new Avalonia.Thickness(0, 0, 0, 2), Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        border.Classes.Add("anaquel-secondary-accent");
        return border;
    }

    private void BuildLayout()
    {
        _previewFind = new PreviewFindBar(PreviewFindTarget);
        _previewHost.PropertyChanged += (_, change) => { if (change.Property == ContentControl.ContentProperty) _previewFind.DocumentChanged(); };
        _preview.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) _previewFind.DocumentChanged(); };
        _tree.Styles.Add(new Style(selector => selector.OfType<TreeViewItem>())
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Avalonia.Thickness(7, 2)),
                new Setter(Avalonia.Layout.Layoutable.MinHeightProperty, 28d),
            },
        });
        _items.Styles.Add(new Avalonia.Styling.Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Avalonia.Thickness(7, 2)),
                new Setter(Avalonia.Layout.Layoutable.MinHeightProperty, 30d),
            },
        });
        _scopeSearch.ItemsSource = new[] { "Todas las bases e Inbox", "Solo este grupo", "Solo esta base o Inbox", "Solo esta carpeta", "Solo lo seleccionado" };
        _scopeSearch.SelectedIndex = 0;
        var addBase = new Button { Content = "Añadir carpeta…", Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        var addFeed = new Button { Content = "Añadir feed…", Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        var updateFeed = new Button { Content = "Actualizar feed", Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        var search = new Button { Content = "Buscar", Margin = new Avalonia.Thickness(8, 0, 8, 0) };
        var searchHelp = new Button { Content = "?", MinWidth = 30 };
        ToolTip.SetTip(searchHelp, "Sintaxis de búsqueda");
        searchHelp.Click += (_, _) => SearchHelpWindow.ShowSingle(this);
        var browse = new Button { Content = "Ir a carpeta…" };
        var refreshFolder = new Button { Content = "Actualizar carpeta" };
        ToolTip.SetTip(refreshFolder, "Volver a leer el contenido de la carpeta actual (F5)");
        var layoutToggle = new Button { Content = "Alternar disposición" };
        ToolTip.SetTip(layoutToggle, "Cambiar entre la lista y la vista previa en horizontal o vertical");
        var captureWeb = new Button { Content = "Capturar página web…" };
        var audioNote = new Button { Content = "Nota de audio" };
        ToolTip.SetTip(audioNote, "Grabar una nota de voz al Inbox mientras la ventana está abierta; después se transcribe si está activado en Configurar audio.");
        var newNote = new Button { Content = "Nueva nota…", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
        _createInboxFolderButton.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        var saveSearch = new Button { Content = "Guardar búsqueda…", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
        addBase.Click += async (_, _) => await AddBaseAsync();
        addFeed.Click += async (_, _) => await AddFeedAsync();
        _removeFeedButton.Click += (_, _) => RemoveSelectedFeed();
        _removeBaseButton.Click += (_, _) => RemoveSelectedBase();
        _editFeedButton.Click += async (_, _) => await EditSelectedFeedAsync();
        _indexSettingsButton.Click += async (_, _) => await ConfigureSelectedIndexAsync();
        _updateIndexButton.Click += async (_, _) => await UpdateIndexAsync();
        _rebuildIndexButton.Click += async (_, _) => await RebuildSelectedIndexAsync();
        _updateAllIndexesButton.Click += async (_, _) => await UpdateAllIndexesAsync();
        updateFeed.Click += async (_, _) => await RefreshSelectedFeedAsync();
        _markReadButton.Click += (_, _) => ToggleSelectedReadState();
        _toggleReadFeedButton.Click += (_, _) => ToggleReadFeedEntries();
        _fullArticleButton.Click += async (_, _) => await FetchSelectedFullArticleAsync();
        _savePdfButton.Click += async (_, _) => await SaveSelectedFeedPdfAsync();
        _summaryButton.Click += async (_, _) => await SummarizeSelectedEntryAsync();
        _translateButton.Click += async (_, _) => await TranslateSelectedEntryAsync();
        _askSelectionButton.Click += async (_, _) => await AskSelectionAsync();
        _askAllDocumentsButton.Click += async (_, _) => await AskAllDocumentsAsync();
        _translateSelectionButton.Click += async (_, _) => await TranslateSelectedDocumentsAsync();
        _summarizeSelectionButton.Click += async (_, _) => await SummarizeSelectedDocumentsAsync();
        _createPdfSelectionButton.Click += async (_, _) => await CreatePdfFromSelectedDocumentsAsync();
        _goToResultFolderButton.Click += (_, _) => GoToSelectedResultFolder();
        _returnToSearchResultsButton.Click += async (_, _) => await ReturnToSearchResultsAsync();
        _audioButton.Click += (_, _) => OpenAudioWindow();
        _audioSettingsButton.Click += async (_, _) => await ConfigureAudioAsync();
        _generalSettingsButton.Click += (_, _) => ShowSettingsMenu(_generalSettingsButton);
        _translatorButton.Click += async (_, _) => await LaunchTranslatorAsync();
        _verifyButton.Click += async (_, _) => await OpenIntegrityWindowAsync();
        _duplicatesButton.Click += async (_, _) => await OpenDuplicatesWindowAsync();
        _macJunkButton.Click += async (_, _) => await OpenMacJunkWindowAsync();
        ToolTip.SetTip(_macJunkButton, "Buscar en las bases los ._*, .DS_Store y parecidos. En un Mac son del sistema: la ventana avisa y solo marca lo que no hace falta.");
        _annotatePdfButton.Click += async (_, _) => await OpenPdfAnnotationAsync();
        ToolTip.SetTip(_annotatePdfButton, "Abrir un PDF en la vista integrada para buscar y anotar páginas.");
        _notesBrowserButton.Click += (_, _) => OpenNotesBrowser();
        ToolTip.SetTip(_notesBrowserButton, "Ver y buscar las anotaciones de los PDF de una carpeta, el Inbox o las bases.");
        ToolTip.SetTip(_verifyButton, "Detectar archivos nuevos, modificados o borrados en las bases.");
        ToolTip.SetTip(_duplicatesButton, "Buscar archivos con contenido duplicado en los índices.");
        search.Click += async (_, _) => await SearchAsync();
        browse.Click += async (_, _) => await GoToFolderAsync();
        refreshFolder.Click += (_, _) => RefreshCurrentFolder();
        layoutToggle.Click += (_, _) => ToggleVerticalLayout();
        captureWeb.Click += async (_, _) => await OpenWebCaptureAsync();
        audioNote.Click += async (_, _) => await RecordAudioNoteAsync();
        _backButton.Click += (_, _) => NavigateHistory(_backHistory, _forwardHistory);
        _forwardButton.Click += (_, _) => NavigateHistory(_forwardHistory, _backHistory);
        _upButton.Click += (_, _) => NavigateUp();
        _revealButton.Click += (_, _) => RevealSelectedInFinder();
        _openButton.Click += (_, _) => OpenSelectedEntry();
        _organizePdfPagesButton.Click += async (_, _) => await OpenSelectedPdfOrganizerAsync();
        _ocrTextButton.Click += async (_, _) => await RecognizeSelectedTextAsync();
        _ocrPdfButton.Click += async (_, _) => await CreateSearchablePdfAsync();
        _runRulesButton.Click += async (_, _) => await RunAutoRulesAsync();
        var rulesMenu = new ContextMenu();
        rulesMenu.Opening += (_, _) => FillRulesMenu(rulesMenu);
        _runRulesButton.ContextMenu = rulesMenu;
        ToolTip.SetTip(_runRulesButton, "Aplicar las reglas activas a la selección. Clic derecho: elegir una sola regla.");
        _combinePdfButton.Click += async (_, _) => await CombineSelectedPdfsAsync();
        _listModeButton.Click += (_, _) => SetFileViewMode("list");
        _iconsModeButton.Click += (_, _) => SetFileViewMode("icons");
        _copyToInboxButton.Click += async (_, _) => await CopySelectedToInboxAsync();
        _moveToInboxButton.Click += async (_, _) => await MoveSelectedToInboxAsync();
        _undoTransferButton.Click += async (_, _) => await UndoLastMoveAsync();
        _editInboxNoteButton.Click += async (_, _) => await EditSelectedInboxTextAsync();
        _copyToFolderButton.Click += async (_, _) => await TransferSelectedToFolderAsync(move: false);
        _moveToFolderButton.Click += async (_, _) => await TransferSelectedToFolderAsync(move: true);
        newNote.Click += async (_, _) => await CreateInboxNoteAsync();
        _createInboxFolderButton.Click += async (_, _) => await CreateInboxFolderAsync();
        _favoriteButton.Click += (_, _) => ToggleCurrentFolderFavorite();
        saveSearch.Click += async (_, _) => await SaveCurrentSearchAsync();
        _removeSavedSearchButton.Click += (_, _) => RemoveSelectedSavedSearch();
        _renameSavedSearchButton.Click += async (_, _) => await RenameSelectedSavedSearchAsync();
        UpdateOcrToggleLabel();
        _ocrToggleButton.Click += (_, _) => ToggleOcr();
        _query.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SearchAsync();
            }
            else if (e.Key == Key.Escape)
            {
                ShowCurrentFolder();
                e.Handled = true;
            }
        };
        KeyDown += async (_, e) =>
        {
            var shifted = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var textInputFocused = IsTextInputFocused(e.Source);
            if (!textInputFocused && e.Key == Key.F10 && shifted && _tree.SelectedItem is TreeViewItem contextItem)
            {
                e.Handled = QueueTreeContextMenu(contextItem);
                return;
            }
            if (_previewFind.HandleStepKey(e)) return;
            if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None)
            {
                ManualWindow.ShowSingle(this);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F3 && (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift) &&
                _items.SelectedItem is SearchHit && _previewMatches.Count > 0)
            {
                StepPreviewMatch(shifted ? -1 : 1);
                e.Handled = true;
                return;
            }
            if (ReferenceEquals(e.Source, _preview) &&
                e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt) && e.Key == Key.I)
            {
                e.Handled = true;
                await RenameInboxItemFromPreviewSelectionAsync(_preview.SelectedText);
                return;
            }
            if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && IsTreeKeySource(e.Source) &&
                GetSelectedTreeFolderToTrash() is { } treeFolderPath)
            {
                e.Handled = true;
                await TrashManagedPathsAsync(new[] { treeFolderPath });
                return;
            }
            if (IsFileListKeySource(e.Source) && ResolveFileListKeyCommand(e.Key, e.KeyModifiers) is { } fileListCommand)
            {
                switch (fileListCommand)
                {
                    case FileListKeyCommand.Open: OpenSelectedEntry(); break;
                    case FileListKeyCommand.NavigateUp: NavigateUp(); break;
                    case FileListKeyCommand.Refresh: RefreshCurrentFolder(); break;
                    case FileListKeyCommand.SelectAll: _items.SelectAll(); break;
                    case FileListKeyCommand.Rename: _ = RenameManagedItemAsync(); break;
                    case FileListKeyCommand.Trash: _ = TrashSelectionAsync(); break;
                }
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers == KeyModifiers.Meta && e.Key == Key.W)
            { Close(); e.Handled = true; return; }
            if (!textInputFocused && e.KeyModifiers == KeyModifiers.Meta && e.Key == Key.C)
            { e.Handled = true; await PutFilesOnClipboardAsync(move: false); return; }
            if (!textInputFocused && e.KeyModifiers == KeyModifiers.Meta && e.Key == Key.X)
            { e.Handled = true; await PutFilesOnClipboardAsync(move: true); return; }
            if (!textInputFocused && e.KeyModifiers == KeyModifiers.Meta && e.Key == Key.V)
            { e.Handled = true; await PasteFilesFromClipboardAsync(); return; }
            if (IsInboxNavigationShortcut(e.Key, e.KeyModifiers, textInputFocused))
            { e.Handled = true; SetCurrentFolder(_inboxDirectory, null, recordHistory: true); return; }
            if (!textInputFocused && MatchesShortcut(e, _config.ShortcutMove))
            { e.Handled = true; await TransferSelectedToFolderAsync(move: true); return; }
            if (!textInputFocused && MatchesShortcut(e, _config.ShortcutCopy))
            { e.Handled = true; await TransferSelectedToFolderAsync(move: false); return; }
            if (!textInputFocused && MatchesShortcut(e, _config.ShortcutUndo))
            { e.Handled = true; await UndoLastMoveAsync(); return; }
            if (!textInputFocused && MatchesShortcut(e, _config.ShortcutGo))
            { e.Handled = true; await GoToFolderAsync(); return; }
            if (IsFeedShortcutSource(e.Source) && IsFeedShortcutModifiers(e.KeyModifiers) &&
                await HandleFeedShortcutAsync(e.Key, shifted))
            {
                e.Handled = true;
                return;
            }
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
            if (e.Key == Key.Back && !shifted && !textInputFocused)
            {
                e.Handled = true;
                await TrashSelectionAsync();
                return;
            }
            switch (e.Key)
            {
                case Key.F when shifted:
                    OpenNameSearch();
                    e.Handled = true;
                    break;
                case Key.F when IsInPreviewPanel(e.Source) && _previewFind.ToggleButton.IsEnabled:
                    _previewFind.SetOpen(true); // with the focus in the preview, ⌘F searches the document in view
                    e.Handled = true;
                    break;
                case Key.F:
                    _query.Focus();
                    _query.SelectAll();
                    e.Handled = true;
                    break;
                case Key.O when !shifted:
                    await AddBaseAsync();
                    e.Handled = true;
                    break;
                case Key.R when !shifted:
                    await UpdateIndexAsync();
                    e.Handled = true;
                    break;
                case Key.N when shifted:
                    await CreateInboxNoteAsync();
                    e.Handled = true;
                    break;
                case Key.A when shifted:
                    OpenAudioWindow();
                    e.Handled = true;
                    break;
            }
        };

        MenuItem Command(string title, Action action)
        {
            var item = new MenuItem { Header = title, Tag = action };
            item.Click += (_, _) => action();
            return item;
        }
        var fileMenuButtonLinks = new List<(MenuItem Item, Button Source)>();
        MenuItem LinkedFileCommand(string title, Action action, Button source)
        {
            var item = Command(title, action);
            fileMenuButtonLinks.Add((item, source));
            return item;
        }
        var appMenu = new Menu();
        var fileMenu = new MenuItem { Header = "Archivo" };
        fileMenu.Items.Add(Command("Cerrar ventana", Close));
        fileMenu.Items.Add(new Separator());
        fileMenu.Items.Add(Command("Añadir carpeta…", () => _ = AddBaseAsync()));
        fileMenu.Items.Add(Command("Ir a la carpeta…", () => _ = GoToFolderAsync()));
        fileMenu.Items.Add(Command("Actualizar carpeta", ShowCurrentFolder));
        fileMenu.Items.Add(Command("Actualizar índice", () => _ = UpdateIndexAsync()));
        fileMenu.Items.Add(new Separator());
        fileMenu.Items.Add(Command("Nueva nota en Inbox…", () => _ = CreateInboxNoteAsync()));
        fileMenu.Items.Add(Command("Nueva carpeta en Inbox…", () => _ = CreateInboxFolderAsync()));
        fileMenu.Items.Add(Command("Nueva carpeta en carpeta actual…", () => _ = CreateFolderHereAsync()));
        fileMenu.Items.Add(Command("Nuevo documento de texto en carpeta actual…", () => _ = CreateTextDocumentAsync(".txt")));
        fileMenu.Items.Add(Command("Nuevo documento Markdown en carpeta actual…", () => _ = CreateTextDocumentAsync(".md")));
        fileMenu.Items.Add(Command("Nuevo documento HTML en carpeta actual…", () => _ = CreateTextDocumentAsync(".html")));
        fileMenu.Items.Add(Command("Nuevo documento HTML antiguo en carpeta actual…", () => _ = CreateTextDocumentAsync(".htm")));
        fileMenu.Items.Add(Command("Importar archivos al Inbox…", () => _ = ImportFilesToInboxAsync()));
        fileMenu.Items.Add(Command("Importar carpetas al Inbox…", () => _ = ImportFoldersToInboxAsync()));
        fileMenu.Items.Add(new Separator());
        fileMenu.Items.Add(Command("Importar configuración…", () => _ = ImportConfigurationAsync()));
        fileMenu.Items.Add(Command("Exportar configuración…", () => _ = ExportConfigurationAsync()));
        fileMenu.Items.Add(Command("Capturar página web…", () => _ = OpenWebCaptureAsync()));
        fileMenu.Items.Add(Command("Nota de audio…", () => _ = RecordAudioNoteAsync()));
        fileMenu.Items.Add(Command("Capturar región de pantalla…", () => StartScreenCapture()));
        fileMenu.Items.Add(Command("Guardar texto del portapapeles en Inbox…", () => _ = SaveClipboardTextAsync()));
        fileMenu.Items.Add(Command("Guardar imagen del portapapeles en Inbox…", () => _ = SaveClipboardImageAsync()));
        fileMenu.Items.Add(Command("Guardar búsqueda actual…", () => _ = SaveCurrentSearchAsync()));
        var editMenu = new MenuItem { Header = "Edición" };
        editMenu.Items.Add(Command("Cortar", CutFocusedTextOrFiles));
        editMenu.Items.Add(Command("Copiar", CopyFocusedTextOrFiles));
        editMenu.Items.Add(Command("Pegar", PasteFocusedTextOrFiles));
        editMenu.Items.Add(new Separator());
        editMenu.Items.Add(Command("Mover selección a…", () => _ = TransferSelectedToFolderAsync(move: true)));
        editMenu.Items.Add(Command("Copiar selección a…", () => _ = TransferSelectedToFolderAsync(move: false)));
        editMenu.Items.Add(Command("Cambiar nombre…", () => _ = RenameManagedItemAsync()));
        editMenu.Items.Add(Command("Deshacer última operación", () => _ = UndoLastMoveAsync()));
        editMenu.Items.Add(new Separator());
        editMenu.Items.Add(Command("Mover selección a la Papelera…", () => _ = TrashSelectionAsync()));
        var windowMenu = new MenuItem { Header = "Ventana" };
        windowMenu.Items.Add(Command("Minimizar", () => WindowState = WindowState.Minimized));
        windowMenu.Items.Add(Command("Zoom", () => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized));
        windowMenu.Items.Add(Command("Alternar pantalla completa", () =>
            WindowState = _windowStatePolicy.ToggleFullScreen(WindowState)));
        windowMenu.Items.Add(new Separator());
        windowMenu.Items.Add(Command("Traer Scrinium al frente", BringToFront));
        var feedsMenu = new MenuItem { Header = "Feeds" };
        feedsMenu.Items.Add(Command("Lector del servidor", () => _ = OpenReaderAsync(false)));
        feedsMenu.Items.Add(Command("Dirección del lector…", () => _ = OpenReaderAsync(true)));
        feedsMenu.Items.Add(new Separator());
        feedsMenu.Items.Add(Command("Añadir feed…", () => _ = AddFeedAsync()));
        feedsMenu.Items.Add(Command("Importar feeds OPML…", () => _ = ImportFeedsOpmlAsync()));
        feedsMenu.Items.Add(Command("Importar feeds de DeskPanel…", () => _ = ImportFeedsFromDeskPanelAsync()));
        feedsMenu.Items.Add(Command("Exportar feeds OPML…", () => _ = ExportFeedsOpmlAsync()));
        feedsMenu.Items.Add(new Separator());
        feedsMenu.Items.Add(Command("Actualizar feed", () => _ = RefreshSelectedFeedAsync()));
        feedsMenu.Items.Add(Command("Abrir artículo en navegador", OpenSelectedFeedLink));
        feedsMenu.Items.Add(new Separator());
        _saveFeedFavoriteMenuItem = Command("Guardar artículo como favorito HTML", () => _ = SaveSelectedFeedFavoriteAsync());
        _saveFeedFavoriteMenuItem.IsEnabled = false;
        feedsMenu.Items.Add(_saveFeedFavoriteMenuItem);
        _feedImagesMenuItem = Command("Cargar imágenes externas", () => _ = ToggleSelectedFeedImagesAsync());
        _feedImagesMenuItem.IsEnabled = false;
        feedsMenu.Items.Add(_feedImagesMenuItem);
        feedsMenu.Items.Add(new Separator());
        feedsMenu.Items.Add(Command("Editar feed…", () => _ = EditSelectedFeedAsync()));
        feedsMenu.Items.Add(Command("Quitar feed", RemoveSelectedFeed));
        feedsMenu.Items.Add(new Separator());
        feedsMenu.Items.Add(Command("Estilo de artículos…", () => _ = ConfigureFeedStyleAsync()));
        _feedPdfProfileMenu = new MenuItem { Header = "Perfil PDF: " + GetFeedPdfProfile(_config.FeedProfile).Name };
        foreach (var profile in PdfProfile.Defaults())
            _feedPdfProfileMenu.Items.Add(Command(profile.Name, () => SetFeedPdfProfile(profile.Name)));
        feedsMenu.Items.Add(_feedPdfProfileMenu);
        var toolsMenu = new MenuItem { Header = "Herramientas" };
        // Every setting in one place, as the tabs of Configuración in Anaquel for Windows; the gear of the side rail shows the same list
        var settingsMenu = new MenuItem { Header = "Ajustes" };
        foreach (var entry in SettingsEntries())
            settingsMenu.Items.Add(entry is null ? new Separator() : Command(entry.Value.Title, entry.Value.Open));
        toolsMenu.Items.Add(settingsMenu);
        toolsMenu.Items.Add(new Separator());
        toolsMenu.Items.Add(Command("Trabajos…", () => JobsWindow.ShowSingle(this, _backgroundJobs)));
        toolsMenu.Items.Add(Command("Ver registro…", () => LogWindow.ShowSingle(this)));
        toolsMenu.Items.Add(new Separator());
        toolsMenu.Items.Add(Command("Activar/desactivar OCR Vision", ToggleOcr));
        toolsMenu.Items.Add(Command("Anotar PDF…", () => _ = OpenPdfAnnotationAsync()));
        toolsMenu.Items.Add(Command("Anotaciones de los PDF…", OpenNotesBrowser));
        toolsMenu.Items.Add(Command("Limpiar datos huérfanos…", () => _ = CleanOrphanDataAsync()));
        toolsMenu.Items.Add(Command("Reconocer selección", () => _ = RecognizeSelectedTextAsync()));
        toolsMenu.Items.Add(Command("Crear PDF con texto…", () => _ = CreateSearchablePdfAsync()));
        toolsMenu.Items.Add(Command("Unir los PDF seleccionados…", () => _ = CombineSelectedPdfsAsync()));
        toolsMenu.Items.Add(new Separator());
        toolsMenu.Items.Add(Command("Audio…", OpenAudioWindow));
        toolsMenu.Items.Add(Command("Verificar cambios…", () => _ = OpenIntegrityWindowAsync()));
        toolsMenu.Items.Add(Command("Buscar duplicados…", () => _ = OpenDuplicatesWindowAsync()));
        toolsMenu.Items.Add(Command("Texto de los PDF…", OpenPdfTextsWindow));
        toolsMenu.Items.Add(Command("Buscar basura de macOS…", () => _ = OpenMacJunkWindowAsync()));
        toolsMenu.Items.Add(Command("Carpetas emparejadas…", () => _ = OpenFolderPairsWindowAsync()));
        toolsMenu.Items.Add(Command("Buscar por nombre de fichero…", OpenNameSearch));
        _askDocumentsMenuItem = Command("Preguntar sobre los resultados…", () => _ = AskSearchResultsAsync());
        _askDocumentsMenuItem.IsEnabled = false;
        toolsMenu.Items.Add(_askDocumentsMenuItem);
        toolsMenu.Items.Add(Command("Preguntar a tus documentos…", () => _ = AskAllDocumentsAsync()));
        toolsMenu.Items.Add(Command("Preguntar a la selección…", () => _ = AskSelectionAsync()));
        toolsMenu.Items.Add(Command("Traducir la selección (mismo formato)…", () => _ = TranslateSelectedDocumentsAsync()));
        toolsMenu.Items.Add(Command("Resumir con IA en ventana editable…", () => _ = SummarizeSelectedDocumentsInWindowsAsync()));
        toolsMenu.Items.Add(Command("Leer manuscrito de la selección (con IA)", () => _ = ReadHandwritingAsync()));
        toolsMenu.Items.Add(Command("Resumir la selección…", () => _ = SummarizeSelectedDocumentsAsync()));
        toolsMenu.Items.Add(Command("Crear PDF de la selección…", () => _ = CreatePdfFromSelectedDocumentsAsync()));
        var backgroundMenu = new MenuItem { Header = "En segundo plano (un fichero)" };
        backgroundMenu.Items.Add(Command("Resumir", () => _ = StartBackgroundJobAsync("summarize")));
        backgroundMenu.Items.Add(Command("Traducir (mismo formato)", () => _ = StartBackgroundJobAsync("translate")));
        backgroundMenu.Items.Add(Command("OCR a PDF con texto", () => _ = CreateSearchablePdfAsync()));
        backgroundMenu.Items.Add(Command("Transcribir audio", () => _ = StartBackgroundJobAsync("transcribe")));
        backgroundMenu.Items.Add(Command("Convertir a ePub", () => _ = StartBackgroundJobAsync("epub")));
        toolsMenu.Items.Add(backgroundMenu);
        toolsMenu.Items.Add(Command("Sintaxis de búsqueda…", () => SearchHelpWindow.ShowSingle(this)));
        toolsMenu.Items.Add(Command("Atajos de teclado…", () => ShortcutsHelpWindow.ShowSingle(this, _machineSettings,
            _config.ShortcutMove, _config.ShortcutCopy, _config.ShortcutGo, _config.ShortcutUndo)));
        toolsMenu.Items.Add(Command("Actualizar todos los índices", () => _ = UpdateAllIndexesAsync()));
        toolsMenu.Items.Add(Command("Administrar índices…", () => _ = OpenIndexesManagerAsync()));
        toolsMenu.Items.Add(Command("Reconstruir el índice actual…", () => _ = RebuildSelectedIndexAsync()));
        toolsMenu.Items.Add(Command("Aplicar reglas automáticas a la selección", () => _ = RunAutoRulesAsync()));
        toolsMenu.Items.Add(Command("Archivar selección por fecha", () => _ = ArchiveSelectedByDateAsync()));
        toolsMenu.Items.Add(Command("Traductor ePub", () => _ = LaunchTranslatorAsync()));
        _reloadSharedProfileMenuItem = Command("Cargar configuración compartida…", () => _ = ReloadSharedProfileAsync());
        UpdateSharedProfileReloadMenuState();
        toolsMenu.Items.Add(_reloadSharedProfileMenuItem);
        var viewMenu = new MenuItem { Header = "Ver" };
        viewMenu.Items.Add(Command("Mostrar carpeta actual", ShowCurrentFolder));
        viewMenu.Items.Add(Command("Alternar disposición lista/vista previa", ToggleVerticalLayout));
        viewMenu.Items.Add(Command("Ficheros como lista", () => SetFileViewMode("list")));
        viewMenu.Items.Add(Command("Ficheros como iconos", () => SetFileViewMode("icons")));
        var sortMenu = new MenuItem { Header = "Ordenar por" };
        sortMenu.Items.Add(Command("Nombre", () => SetFileSort(FileSortKey.Name)));
        sortMenu.Items.Add(Command("Fecha de modificación", () => SetFileSort(FileSortKey.Modified)));
        sortMenu.Items.Add(Command("Tipo", () => SetFileSort(FileSortKey.Type)));
        sortMenu.Items.Add(Command("Tamaño", () => SetFileSort(FileSortKey.Size)));
        sortMenu.Items.Add(new Separator());
        sortMenu.Items.Add(Command("Invertir orden", ToggleFileSortDirection));
        viewMenu.Items.Add(sortMenu);
        viewMenu.Items.Add(Command("Alternar ventana flotante", ToggleAlwaysOnTop));
        viewMenu.Items.Add(Command("Vista PDF integrada…", () => _ = PreviewSelectedPdfAsync()));
        viewMenu.Items.Add(Command("Vista Markdown enriquecida…", () => _ = PreviewSelectedMarkdownAsync()));
        viewMenu.Items.Add(Command("Vista Office enriquecida…", () => _ = PreviewSelectedOfficeAsync()));
        viewMenu.Items.Add(Command("Vista rápida en macOS", PreviewSelectedInQuickLook));
        viewMenu.Items.Add(Command("Ajustes del índice…", () => _ = ConfigureSelectedIndexAsync()));
        viewMenu.Items.Add(Command("Quitar base", RemoveSelectedBase));
        viewMenu.Items.Add(Command("Marcar carpeta como favorita", ToggleCurrentFolderFavorite));
        viewMenu.Items.Add(Command("Renombrar búsqueda guardada…", () => _ = RenameSelectedSavedSearchAsync()));
        viewMenu.Items.Add(Command("Quitar búsqueda guardada", RemoveSelectedSavedSearch));
        appMenu.Items.Add(fileMenu);
        appMenu.Items.Add(editMenu);
        appMenu.Items.Add(feedsMenu);
        appMenu.Items.Add(toolsMenu);
        appMenu.Items.Add(viewMenu);
        appMenu.Items.Add(windowMenu);
        var helpMenu = new MenuItem { Header = "Ayuda" };
        helpMenu.Items.Add(Command("Manual de Scrinium", () => ManualWindow.ShowSingle(this)));
        helpMenu.Items.Add(Command("Atajos de teclado…", () => ShortcutsHelpWindow.ShowSingle(this, _machineSettings,
            _config.ShortcutMove, _config.ShortcutCopy, _config.ShortcutGo, _config.ShortcutUndo)));
        appMenu.Items.Add(helpMenu);
        _applicationMenu = appMenu;

        // Top bar, as in Anaquel for Windows: bases and indexes, capture, rules and view on the left; the search on the right
        var indexes = new Button { Content = "Índices…" };
        ToolTip.SetTip(indexes, "Crear, actualizar y reconstruir los índices de búsqueda");
        indexes.Click += async (_, _) => await OpenIndexesManagerAsync();
        var shortcuts = new Button { Content = "Atajos de teclado" };
        ToolTip.SetTip(shortcuts, "Chuleta de atajos de teclado");
        shortcuts.Click += (_, _) => ShortcutsHelpWindow.ShowSingle(this, _machineSettings,
            _config.ShortcutMove, _config.ShortcutCopy, _config.ShortcutGo, _config.ShortcutUndo);
        ToolTip.SetTip(addBase, "Añadir una carpeta como base (⌘O)");
        ToolTip.SetTip(_removeBaseButton, "Quitar la base seleccionada de la lista (no borra nada)");
        ToolTip.SetTip(_updateAllIndexesButton, "Actualizar todos los índices en segundo plano (otro clic los pausa)");
        ToolTip.SetTip(captureWeb, "Guardar una página web como PDF y/o Markdown en el Inbox");
        ToolTip.SetTip(saveSearch, "Guardar esta búsqueda en «Búsquedas» (carpeta inteligente)");
        ToolTip.SetTip(search, "Buscar en los índices (Intro)");
        ToolTip.SetTip(searchHelp, "Ayuda de la sintaxis de búsqueda (frases, AND/OR/NOT, comodines…)");
        searchHelp.Content = "Sintaxis de búsqueda";
        saveSearch.Margin = searchHelp.Margin = search.Margin = default;
        MacIcons.Iconize(addBase, "FolderPlus");
        MacIcons.Iconize(_removeBaseButton, "FolderRemove");
        MacIcons.Iconize(indexes, "DatabaseSearch");
        MacIcons.Iconize(_updateAllIndexesButton, "DatabaseRefresh");
        MacIcons.Iconize(captureWeb, "WebPlus");
        MacIcons.Iconize(audioNote, "Microphone");
        MacIcons.Iconize(_runRulesButton, "PlayCircleOutline");
        MacIcons.Iconize(layoutToggle, "DockBottom", _ => _config.VerticalLayout ? "DockRight" : "DockBottom");
        MacIcons.Iconize(shortcuts, "KeyboardOutline");
        MacIcons.Iconize(saveSearch, "BookmarkPlusOutline");
        MacIcons.Iconize(searchHelp, "HelpCircleOutline");
        MacIcons.Iconize(search, "Magnify");
        layoutToggle.Click += (_, _) => layoutToggle.Content = "Alternar disposición";
        var topTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in new Control[]
                 {
                     addBase, _removeBaseButton, MacIcons.Separator(), indexes, _updateAllIndexesButton, MacIcons.Separator(),
                     captureWeb, audioNote, MacIcons.Separator(), _runRulesButton, MacIcons.Separator(), layoutToggle, shortcuts,
                 })
        {
            if (control is Button button) button.Margin = new Avalonia.Thickness(1, 0);
            topTools.Children.Add(control);
        }
        var searchToolbar = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
        };
        _query.Margin = new Avalonia.Thickness(16, 0, 8, 0);
        _query.MinWidth = 200;
        _query.VerticalAlignment = VerticalAlignment.Center;
        _scopeSearch.Margin = new Avalonia.Thickness(0, 0, 4, 0);
        _scopeSearch.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(topTools, 0);
        Grid.SetColumn(_query, 1);
        Grid.SetColumn(_scopeSearch, 2);
        Grid.SetColumn(saveSearch, 3);
        Grid.SetColumn(searchHelp, 4);
        Grid.SetColumn(search, 5);
        searchToolbar.Children.Add(topTools);
        searchToolbar.Children.Add(_query);
        searchToolbar.Children.Add(_scopeSearch);
        searchToolbar.Children.Add(saveSearch);
        searchToolbar.Children.Add(searchHelp);
        searchToolbar.Children.Add(search);
        var toolbar = new Border
        {
            Background = MacIcons.ChromeBrush,
            BorderBrush = MacIcons.DividerBrush,
            BorderThickness = new Avalonia.Thickness(0, 0, 0, 1),
            Padding = new Avalonia.Thickness(10, 6),
            Child = searchToolbar,
        };
        if (OperatingSystem.IsMacOS())
            NativeMenu.SetMenu(this, ConvertToNativeMenu(appMenu));
        else
            DockPanel.SetDock(appMenu, Dock.Top);

        // Side rail with the tools that open their own window or place, as in Anaquel for Windows
        var inboxRail = MacIcons.Create("Inbox", "Ir al Inbox", cssClass: MacIcons.RailClass);
        inboxRail.Click += (_, _) => SetCurrentFolder(_inboxDirectory, null, recordHistory: true);
        var feedsRail = MacIcons.Create("Rss", "Ir a los feeds", cssClass: MacIcons.RailClass);
        feedsRail.Click += (_, _) =>
        {
            if (_tree.Items.OfType<TreeViewItem>().FirstOrDefault(item => item.Tag is FeedTag { IsAll: true }) is { } feeds)
                _tree.SelectedItem = feeds;
        };
        var appsRail = AppsRailButton();
        var logRail = MacIcons.Create("TextShort", "Registro", "Ver el registro de la aplicación", MacIcons.RailClass);
        logRail.Click += (_, _) => LogWindow.ShowSingle(this);
        var manualRail = MacIcons.Create("BookOpenPageVariantOutline", "Manual", "Todo lo que hace Scrinium, explicado y con buscador (F1)", MacIcons.RailClass);
        manualRail.Click += (_, _) => ManualWindow.ShowSingle(this);
        ToolTip.SetTip(_audioButton, "Procesar los audios de la carpeta de entrada; el resultado va al Inbox");
        ToolTip.SetTip(_askSelectionButton, "La IA responde solo con los ficheros seleccionados, sin buscar antes");
        ToolTip.SetTip(_askAllDocumentsButton, "La IA responde con pasajes de los índices y cita las fuentes");
        ToolTip.SetTip(_translatorButton, "Abrir el Traductor de ePub");
        ToolTip.SetTip(_generalSettingsButton, "Generales, IA, audio, OCR, web, apariencia, reglas…");
        ToolTip.SetTip(_audioSettingsButton, "Transcripción, carpeta de entrada y nota de audio");
        var railButtons = new (Button Button, string Icon)[]
        {
            (_audioButton, "Waveform"), (_notesBrowserButton, "CommentTextMultipleOutline"), (_annotatePdfButton, "FileEditOutline"),
            (_askSelectionButton, "FileQuestionOutline"), (_askAllDocumentsButton, "ChatQuestionOutline"), (_verifyButton, "FileCheckOutline"),
            (_duplicatesButton, "ContentDuplicate"), (_macJunkButton, "Broom"), (_jobsButton, "TimerSandEmpty"), (_translatorButton, "BookOpenVariant"), (_ocrToggleButton, "TextRecognition"),
            (_audioSettingsButton, "MicrophoneSettings"), (_generalSettingsButton, "Cog"),
        };
        foreach (var (button, icon) in railButtons)
        {
            button.Margin = default;
            MacIcons.Iconize(button, icon, cssClass: MacIcons.RailClass);
        }
        MacIcons.Describe(_ocrToggleButton, "Reconocer el texto de imágenes y PDF escaneados al indexar. Clic: activar o desactivar");
        InitJobsButton();
        var railTop = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var control in new Control[]
                 {
                     inboxRail, feedsRail, appsRail, MacIcons.Separator(vertical: false), _audioButton, _notesBrowserButton, _annotatePdfButton,
                     _askSelectionButton, _askAllDocumentsButton, _verifyButton, _duplicatesButton, _macJunkButton, _ocrToggleButton, _jobsButton,
                 })
            railTop.Children.Add(control);
        var railBottom = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var control in new Control[] { logRail, _audioSettingsButton, _generalSettingsButton, manualRail })
            railBottom.Children.Add(control);
        var railPanel = new DockPanel();
        DockPanel.SetDock(railBottom, Dock.Bottom);
        railPanel.Children.Add(railBottom);
        railPanel.Children.Add(railTop);
        var rail = new Border
        {
            Background = MacIcons.ChromeBrush,
            BorderBrush = MacIcons.DividerBrush,
            BorderThickness = new Avalonia.Thickness(0, 0, 1, 0),
            Padding = new Avalonia.Thickness(4, 6),
            Child = railPanel,
        };

        AddHandler(KeyDownEvent, OnFeedShortcutTunnel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // In a feed the letters are commands, not the search by name of the list
        _items.AddHandler(TextInputEvent, (_, e) => { if (IsShowingFeed) e.Handled = true; }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _items.ItemTemplate = new FuncDataTemplate<object>((item, _) => CreateItemView(item), supportsRecycling: false);
        _items.SizeChanged += (_, _) => ConstrainFileListRowWidths();
        _fileListHeaderScroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden;
        _fileListHeaderScroll.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        _fileListHeaderScroll.Content = _fileListHeader;
        _items.Loaded += (_, _) => AttachFileListScrollSync();
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _items.PropertyChanged += (_, change) =>
        {
            if (change.Property == ItemsControl.ItemsSourceProperty) ApplyFileViewMode();
        };
        ApplyFileViewMode();
        _items.SelectionMode = SelectionMode.Multiple;
        var itemContextMenu = new ContextMenu();
        var newDocumentMenu = new MenuItem { Header = "Nuevo" };
        newDocumentMenu.Items.Add(Command("Carpeta…", () => _ = CreateFolderHereAsync()));
        newDocumentMenu.Items.Add(Command("Documento de texto (.txt)", () => _ = CreateTextDocumentAsync(".txt")));
        newDocumentMenu.Items.Add(Command("Documento Markdown (.md)", () => _ = CreateTextDocumentAsync(".md")));
        newDocumentMenu.Items.Add(Command("Documento HTML (.html)", () => _ = CreateTextDocumentAsync(".html")));
        newDocumentMenu.Items.Add(Command("Documento HTML antiguo (.htm)", () => _ = CreateTextDocumentAsync(".htm")));
        itemContextMenu.Items.Add(newDocumentMenu);
        itemContextMenu.Items.Add(new Separator());
        itemContextMenu.Items.Add(LinkedFileCommand("Abrir", OpenSelectedEntry, _openButton));
        _editInboxNoteContextItem = LinkedFileCommand("Editar texto del Inbox…", () => _ = EditSelectedInboxTextAsync(), _editInboxNoteButton);
        itemContextMenu.Items.Add(_editInboxNoteContextItem);
        _editInboxOfficeContextItem = Command("Editar documento Office del Inbox…", () => _ = EditInboxOfficeAsync());
        _editInboxOfficeContextItem.IsEnabled = false;
        itemContextMenu.Items.Add(_editInboxOfficeContextItem);
        itemContextMenu.Items.Add(LinkedFileCommand("Resumir con IA…", () => _ = SummarizeSelectedDocumentsInWindowsAsync(), _summarizeSelectionButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Preguntar a la selección…", () => _ = AskSelectionAsync(), _askSelectionButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Traducir la selección (mismo formato)…", () => _ = TranslateSelectedDocumentsAsync(), _translateSelectionButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Resumir la selección…", () => _ = SummarizeSelectedDocumentsAsync(), _summarizeSelectionButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Crear PDF de la selección…", () => _ = CreatePdfFromSelectedDocumentsAsync(), _createPdfSelectionButton));
        var quickLookMenuItem = Command("Vista rápida", PreviewSelectedInQuickLook);
        itemContextMenu.Items.Add(quickLookMenuItem);
        _goToResultContextItem = LinkedFileCommand("Ir a la carpeta del resultado", GoToSelectedResultFolder, _goToResultFolderButton);
        _goToResultContextItem.IsEnabled = false;
        itemContextMenu.Items.Add(_goToResultContextItem);
        var pdfPreviewMenuItem = Command("Vista PDF integrada…", () => _ = PreviewSelectedPdfAsync());
        itemContextMenu.Items.Add(pdfPreviewMenuItem);
        var markdownPreviewMenuItem = Command("Vista Markdown enriquecida…", () => _ = PreviewSelectedMarkdownAsync());
        itemContextMenu.Items.Add(markdownPreviewMenuItem);
        var officePreviewMenuItem = Command("Vista Office enriquecida…", () => _ = PreviewSelectedOfficeAsync());
        itemContextMenu.Items.Add(officePreviewMenuItem);
        itemContextMenu.Items.Add(LinkedFileCommand("Mostrar en Finder", RevealSelectedInFinder, _revealButton));
        var currentFolderRevealMenuItem = Command("Mostrar carpeta actual en Finder", RevealCurrentFolderInFinder);
        itemContextMenu.Items.Add(currentFolderRevealMenuItem);
        itemContextMenu.Items.Add(new Separator());
        itemContextMenu.Items.Add(Command("Actualizar carpeta", RefreshCurrentFolder));
        itemContextMenu.Items.Add(LinkedFileCommand("Subir carpeta", NavigateUp, _upButton));
        itemContextMenu.Items.Add(Command("Ir a carpeta…", () => _ = GoToFolderAsync()));
        itemContextMenu.Items.Add(LinkedFileCommand("Alternar favorito de la carpeta actual", ToggleCurrentFolderFavorite, _favoriteButton));
        itemContextMenu.Items.Add(new Separator());
        itemContextMenu.Items.Add(Command("Cortar", () => _ = PutFilesOnClipboardAsync(move: true)));
        itemContextMenu.Items.Add(Command("Copiar", () => _ = PutFilesOnClipboardAsync(move: false)));
        itemContextMenu.Items.Add(Command("Pegar aquí", () => _ = PasteFilesFromClipboardAsync()));
        itemContextMenu.Items.Add(new Separator());
        itemContextMenu.Items.Add(LinkedFileCommand("Copiar a Inbox", () => _ = CopySelectedToInboxAsync(), _copyToInboxButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Mover a Inbox…", () => _ = MoveSelectedToInboxAsync(), _moveToInboxButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Copiar a carpeta…", () => _ = TransferSelectedToFolderAsync(move: false), _copyToFolderButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Mover a carpeta…", () => _ = TransferSelectedToFolderAsync(move: true), _moveToFolderButton));
        var renameMenuItem = Command("Cambiar nombre…", () => _ = RenameManagedItemAsync());
        itemContextMenu.Items.Add(renameMenuItem);
        var trashMenuItem = Command("Mover a la Papelera…", () => _ = TrashSelectionAsync());
        itemContextMenu.Items.Add(trashMenuItem);
        itemContextMenu.Items.Add(LinkedFileCommand("Deshacer lo último", () => _ = UndoLastMoveAsync(), _undoTransferButton));
        itemContextMenu.Items.Add(new Separator());
        itemContextMenu.Items.Add(LinkedFileCommand("Reconocer texto OCR", () => _ = RecognizeSelectedTextAsync(), _ocrTextButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Crear PDF buscable", () => _ = CreateSearchablePdfAsync(), _ocrPdfButton));
        // «OCR en un idioma concreto» (Anaquel 1.24.0): for a document in a language that is not active, without detecting
        var ocrLanguageMenu = new MenuItem { Header = "OCR en un idioma concreto" };
        foreach (var language in MacOcrLanguages.Known)
        {
            var key = language.Key;
            var languageMenu = new MenuItem { Header = language.Name };
            var recognize = new MenuItem { Header = "Reconocer texto" };
            recognize.Click += async (_, _) => await RecognizeSelectedTextAsync(key);
            var searchable = new MenuItem { Header = "Crear PDF buscable" };
            searchable.Click += async (_, _) => await CreateSearchablePdfAsync(key);
            languageMenu.Items.Add(recognize);
            languageMenu.Items.Add(searchable);
            ocrLanguageMenu.Items.Add(languageMenu);
        }
        itemContextMenu.Items.Add(ocrLanguageMenu);
        var ocrAppMenuItem = Command("Abrir en " + OcrAppLink.Name, () => _ = OpenInOcrAppAsync());
        itemContextMenu.Items.Add(ocrAppMenuItem);
        var handwritingMenuItem = Command("Leer manuscrito (con IA)", () => _ = ReadHandwritingAsync());
        itemContextMenu.Items.Add(handwritingMenuItem);
        itemContextMenu.Items.Add(LinkedFileCommand("Organizar páginas PDF…", () => _ = OpenSelectedPdfOrganizerAsync(), _organizePdfPagesButton));
        itemContextMenu.Items.Add(LinkedFileCommand("Unir los PDF seleccionados…", () => _ = CombineSelectedPdfsAsync(), _combinePdfButton));
        var pdfNotesMenu = new MenuItem { Header = "Anotaciones del PDF" };
        pdfNotesMenu.Items.Add(Command("Extraer las anotaciones a Markdown", () => _ = ExtractPdfNotesToMarkdownAsync()));
        pdfNotesMenu.Items.Add(Command("Extraer las páginas con anotaciones a un PDF", () => _ = ExtractAnnotatedPagesAsync()));
        itemContextMenu.Items.Add(pdfNotesMenu);
        var relatedMenu = new MenuItem { Header = "Documentos relacionados", IsVisible = false };
        itemContextMenu.Items.Add(relatedMenu);
        var calibreMenuItem = Command("Abrir con el lector de Calibre", OpenWithCalibre);
        itemContextMenu.Items.Add(calibreMenuItem);
        var epubMenuItem = Command("Convertir a ePub (Calibre)", () => _ = ConvertToEpubAsync());
        itemContextMenu.Items.Add(epubMenuItem);
        var linkMenu = new MenuItem { Header = "Copiar enlace al documento" };
        linkMenu.Items.Add(Command("Enlace (scrinium://…)", () => _ = CopyDocLinkAsync(markdown: false)));
        linkMenu.Items.Add(Command("Enlace en Markdown", () => _ = CopyDocLinkAsync(markdown: true)));
        itemContextMenu.Items.Add(linkMenu);
        var setItemProject = ProjectEntryIn(itemContextMenu);
        PrepareOnOpening(itemContextMenu, () =>
        {
            foreach (var link in fileMenuButtonLinks) link.Item.IsEnabled = link.Source.IsEnabled;
            if (_editInboxNoteContextItem is not null) _editInboxNoteContextItem.Header = MacIcons.LabelOf(_editInboxNoteButton);
            currentFolderRevealMenuItem.IsEnabled = _currentFolderPath is { } currentFolder && Directory.Exists(currentFolder);
            var selectedPaths = GetSelectedCopyPaths();
            var exists = (Func<string, bool>)(path => File.Exists(path) || Directory.Exists(path));
            var canReveal = CanRevealSelectedEntries(selectedPaths, exists);
            _revealButton.IsEnabled = canReveal;
            foreach (var link in fileMenuButtonLinks.Where(link => ReferenceEquals(link.Source, _revealButton)))
                link.Item.IsEnabled = canReveal;
            var selectedFile = GetSelectedFilePath();
            quickLookMenuItem.IsEnabled = selectedFile is { } quickLookPath && File.Exists(quickLookPath);
            var extension = selectedFile is null ? "" : Path.GetExtension(selectedFile);
            var selectedFileExists = selectedFile is not null && File.Exists(selectedFile);
            pdfPreviewMenuItem.IsEnabled = selectedFileExists && string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
            pdfNotesMenu.IsEnabled = SelectedPdfPaths().Count > 0;
            handwritingMenuItem.Header = _handwritingCts is null ? "Leer manuscrito (con IA)" : "Cancelar la lectura del manuscrito";
            handwritingMenuItem.IsEnabled = _handwritingCts is not null || selectedPaths.Any(path => File.Exists(path) && MacVisionOcrProvider.SupportsPath(path));
            ocrLanguageMenu.IsEnabled = _ocrTextButton.IsEnabled || _ocrPdfButton.IsEnabled;
            // Only for what it can open; without the program it stays visible but off
            ocrAppMenuItem.IsVisible = OcrAppLink.Accepts(selectedPaths, MacVisionOcrProvider.ImageExtensions);
            ocrAppMenuItem.IsEnabled = FindOcrApp() is not null;
            ToolTip.SetTip(ocrAppMenuItem, ocrAppMenuItem.IsEnabled ? null : $"{OcrAppLink.Name} no está en /Applications ni en ~/Applications.");
            FillRelatedMenu(relatedMenu, selectedPaths);
            setItemProject(selectedPaths.Count == 1 && Directory.Exists(selectedPaths[0]) ? selectedPaths[0] : null);
            linkMenu.IsEnabled = selectedPaths.Count == 1 && File.Exists(selectedPaths[0]);
            var books = selectedPaths.Any(path => CalibreBooks.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
            calibreMenuItem.IsVisible = books;
            calibreMenuItem.IsEnabled = books && CalibreViewer() is not null;
            ToolTip.SetTip(calibreMenuItem, CalibreViewer() is null ? "Calibre no está instalado en /Applications ni en ~/Applications." : null);
            // «Convertir a ePub»: for anything Calibre reads; without Calibre it stays visible but off
            epubMenuItem.IsVisible = SelectionHasConvertible();
            epubMenuItem.IsEnabled = FindCalibreConverter() is not null;
            ToolTip.SetTip(epubMenuItem, FindCalibreConverter() is null ? "Calibre no está instalado en /Applications ni en ~/Applications."
                : "Convierte a ePub con Calibre; con varios del mismo tipo pregunta si quieres uno solo o uno por fichero");
            markdownPreviewMenuItem.IsEnabled = selectedFileExists && (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                                                extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase));
            officePreviewMenuItem.IsEnabled = selectedFileExists && new[] { ".rtf", ".doc", ".dot", ".docx", ".odt", ".xlsx", ".pptx", ".xls", ".xlt", ".ppt", ".pps", ".pot" }
                .Contains(extension, StringComparer.OrdinalIgnoreCase);
            var roots = _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory).ToArray();
            bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
            renameMenuItem.IsEnabled = CanRenameManagedChild(selectedPaths, roots, Exists, HasPendingMoveFor);
            trashMenuItem.IsEnabled = CanTrashManagedChildren(selectedPaths, roots, Exists);
        });
        _fileItemContextMenu = itemContextMenu;

        var backgroundContextMenu = new ContextMenu();
        var backgroundNewMenu = new MenuItem { Header = "Nuevo" };
        backgroundNewMenu.Items.Add(Command("Carpeta…", () => _ = CreateFolderHereAsync()));
        backgroundNewMenu.Items.Add(Command("Documento de texto (.txt)", () => _ = CreateTextDocumentAsync(".txt")));
        backgroundNewMenu.Items.Add(Command("Documento Markdown (.md)", () => _ = CreateTextDocumentAsync(".md")));
        backgroundNewMenu.Items.Add(Command("Documento HTML (.html)", () => _ = CreateTextDocumentAsync(".html")));
        backgroundNewMenu.Items.Add(Command("Documento HTML antiguo (.htm)", () => _ = CreateTextDocumentAsync(".htm")));
        backgroundContextMenu.Items.Add(backgroundNewMenu);
        backgroundContextMenu.Items.Add(new Separator());
        backgroundContextMenu.Items.Add(Command("Pegar aquí", () => _ = PasteFilesFromClipboardAsync()));
        backgroundContextMenu.Items.Add(Command("Actualizar carpeta", RefreshCurrentFolder));
        backgroundContextMenu.Items.Add(new Separator());
        var backgroundUp = Command("Subir carpeta", NavigateUp);
        var backgroundGo = Command("Ir a carpeta…", () => _ = GoToFolderAsync());
        var backgroundFavorite = Command("Alternar favorito de la carpeta actual", ToggleCurrentFolderFavorite);
        var backgroundUndo = Command("Deshacer lo último", () => _ = UndoLastMoveAsync());
        var backgroundReveal = Command("Mostrar carpeta actual en Finder", RevealCurrentFolderInFinder);
        backgroundContextMenu.Items.Add(backgroundUp);
        backgroundContextMenu.Items.Add(backgroundGo);
        backgroundContextMenu.Items.Add(backgroundFavorite);
        backgroundContextMenu.Items.Add(backgroundUndo);
        backgroundContextMenu.Items.Add(new Separator());
        backgroundContextMenu.Items.Add(backgroundReveal);
        var setBackgroundProject = ProjectEntryIn(backgroundContextMenu);
        PrepareOnOpening(backgroundContextMenu, () =>
        {
            backgroundUp.IsEnabled = _upButton.IsEnabled;
            backgroundFavorite.IsEnabled = _currentFolderPath is not null &&
                (_config.Bases.Any(definition => IsWithinRoot(_currentFolderPath, definition.BaseRoot)) || IsWithinRoot(_currentFolderPath, _inboxDirectory));
            backgroundUndo.IsEnabled = _moveHistory.Count > 0;
            setBackgroundProject(_currentFolderPath);
            backgroundReveal.IsEnabled = !string.IsNullOrWhiteSpace(_currentFolderPath) && Directory.Exists(_currentFolderPath);
        });
        DragDrop.SetAllowDrop(_items, true);
        DragDrop.AddDragOverHandler(_items, (_, e) =>
        {
            var internalPaths = e.DataTransfer.TryGetValue(InternalPathFormat);
            var payloadKind = ClassifyDropPayload(internalPaths, DataTransferExtensions.Contains(e.DataTransfer, DataFormat.File));
            if (payloadKind == DropPayloadKind.InternalPaths && internalPaths is { Count: > 0 })
            {
                var target = ResolveListDropTarget(e.Source);
                var valid = target is not null && CanDropInternalPaths(internalPaths, target);
                HighlightListDropRow(e.Source, valid);
                e.DragEffects = valid
                    ? e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? DragDropEffects.Copy : DragDropEffects.Move
                    : DragDropEffects.None;
            }
            else
            {
                var target = ResolveListDropTarget(e.Source);
                var valid = payloadKind == DropPayloadKind.NativeFiles && target is not null && CanAcceptExternalDrop(target);
                HighlightListDropRow(e.Source, valid);
                e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            }
            e.Handled = true;
        });
        DragDrop.AddDropHandler(_items, async (_, e) =>
        {
            var internalPaths = e.DataTransfer.TryGetValue(InternalPathFormat);
            var payloadKind = ClassifyDropPayload(internalPaths, DataTransferExtensions.Contains(e.DataTransfer, DataFormat.File));
            if (payloadKind == DropPayloadKind.InternalPaths && internalPaths is { Count: > 0 })
            {
                e.Handled = true;
                var target = ResolveListDropTarget(e.Source);
                if (target is null || !CanDropInternalPaths(internalPaths, target))
                { e.DragEffects = DragDropEffects.None; return; }
                _internalDropHandledDuringDrag = true;
                var move = !e.KeyModifiers.HasFlag(KeyModifiers.Alt);
                e.DragEffects = move ? DragDropEffects.Move : DragDropEffects.Copy;
                await TransferPathsToFolderAsync(internalPaths, target, move);
                return;
            }
            if (payloadKind != DropPayloadKind.NativeFiles) return;
            e.Handled = true;
            var nativeTarget = ResolveListDropTarget(e.Source);
            if (nativeTarget is null || !CanAcceptExternalDrop(nativeTarget))
            { e.DragEffects = DragDropEffects.None; return; }
            e.DragEffects = DragDropEffects.Copy;
            var paths = MacStorageItemPaths.GetLocalPathsAndDispose(e.DataTransfer.TryGetFiles());
            var copiedItems = new List<(string Source, string Destination)>();
            var result = await Task.Run(() => InboxImportService.CopyToFolderWithReadPolicy(paths, nativeTarget, copiedItems, CanCopyManagedSource));
            PushCopyHistoryBatch(copiedItems);
            RefreshTree();
            if (_items.ItemsSource is IEnumerable<FileEntry>) ShowCurrentFolder();
            if (result.Copied > 0)
                await RefreshIndexesForPathsAsync(new[] { nativeTarget });
            _status.Text = paths.Length == 0 ? "No se recibieron archivos locales desde Finder." :
                $"Copiados {result.Copied} de {paths.Length} elementos a «{Path.GetFileName(Path.TrimEndingDirectorySeparator(nativeTarget))}». Los originales no se modificaron." +
                (result.SkippedLinks > 0 ? $" Se omitieron {result.SkippedLinks} enlaces." : "") +
                (result.Errors.Count > 0 ? " Errores: " + string.Join(" · ", result.Errors) : "");
        });
        AttachDragFeedback(_items);
        AttachDragFeedback(_tree);
        _items.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var row = (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (e.GetCurrentPoint(_items).Properties.IsRightButtonPressed)
            {
                if (row?.DataContext is { } clickedItem && clickedItem is FileEntry or SearchHit &&
                    _items.SelectedItems?.Contains(clickedItem) != true)
                    _items.SelectedItem = clickedItem;
                ClearInternalDrag();
                return;
            }
            var clickedPath = PathForListItem(row?.DataContext);
            var selected = GetSelectedCopyPaths();
            var dragPaths = clickedPath is null || selected.Any(path => PathsEqual(path, clickedPath))
                ? selected
                : new[] { clickedPath };
            PrepareInternalDrag(e, _items, dragPaths);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _items.ContextRequested += (_, e) =>
        {
            var row = (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            ContextMenu? menu = null;
            Control? target = null;
            if (row?.DataContext is DevonthinkItem record)
            {
                _items.SelectedItem = record;
                menu = CreateDevonthinkItemMenu(record);
                target = row;
            }
            else if (row?.DataContext is { } clickedItem && clickedItem is FileEntry or SearchHit)
            {
                if (_items.SelectedItems?.Contains(clickedItem) != true)
                    _items.SelectedItem = clickedItem;
                menu = _fileItemContextMenu;
                target = row;
            }
            else if (row is null)
            {
                menu = backgroundContextMenu;
                target = _items;
            }

            if (target is null || menu is null) return;
            e.Handled = true;
            // macOS delivers secondary clicks as ContextRequested after the pointer sequence.
            // Open on the next UI turn so the native gesture cannot immediately dismiss it.
            Dispatcher.UIThread.Post(() =>
            {
                target.ContextMenu = menu;
                menu.PlacementTarget = target;
                (menu.Tag as Action)?.Invoke();
                menu.Open(target);
            }, DispatcherPriority.Input);
        };
        _items.AddHandler(PointerMovedEvent, async (_, e) => await TryStartInternalDragAsync(e, _items), RoutingStrategies.Bubble, handledEventsToo: true);
        _items.AddHandler(PointerReleasedEvent, (_, _) => ClearInternalDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        _tree.ContextRequested += (_, e) =>
        {
            var item = FindTreeItemAtSource(e.Source);
            e.Handled = QueueTreeContextMenu(item);
        };
        _tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var item = FindTreeItemAtSource(e.Source);
            if (e.GetCurrentPoint(_tree).Properties.IsRightButtonPressed)
            {
                ClearInternalDrag();
                e.Handled = QueueTreeContextMenu(item);
                return;
            }
            if (item?.Tag is not FolderTag folder || PathsEqual(folder.Path, folder.Definition?.BaseRoot ?? _inboxDirectory))
            {
                ClearInternalDrag();
                return;
            }
            PrepareInternalDrag(e, _tree, new[] { folder.Path });
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        _tree.AddHandler(PointerMovedEvent, async (_, e) => await TryStartInternalDragAsync(e, _tree), RoutingStrategies.Bubble, handledEventsToo: true);
        _tree.AddHandler(PointerReleasedEvent, (_, _) => ClearInternalDrag(), RoutingStrategies.Bubble, handledEventsToo: true);

        var treePanel = new DockPanel { Margin = new Avalonia.Thickness(12, 0, 6, 12), MinWidth = 190 };
        var treeHeader = new Grid { Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        treeHeader.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        treeHeader.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var treeTitle = new TextBlock { Text = "Carpetas", FontSize = 17, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        treeHeader.Children.Add(treeTitle);
        ToolTip.SetTip(_treeActionsButton, "Abrir las acciones del nodo seleccionado");
        MacIcons.Iconize(_treeActionsButton, "DotsHorizontal");
        Grid.SetColumn(_treeActionsButton, 1);
        treeHeader.Children.Add(_treeActionsButton);
        DockPanel.SetDock(treeHeader, Dock.Top);
        treePanel.Children.Add(treeHeader);
        var treeAccent = CreateSecondaryAccentRule();
        DockPanel.SetDock(treeAccent, Dock.Top);
        treePanel.Children.Add(treeAccent);
        treePanel.Children.Add(_tree);

        var itemPanel = new DockPanel { Margin = new Avalonia.Thickness(6, 0, 6, 12), MinWidth = 240 };
        var itemTitle = new TextBlock { Text = "Contenido", FontSize = 17, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(itemTitle, Dock.Top);
        itemPanel.Children.Add(itemTitle);
        var itemAccent = CreateSecondaryAccentRule();
        DockPanel.SetDock(itemAccent, Dock.Top);
        itemPanel.Children.Add(itemAccent);
        var itemToolbar = BuildItemToolbar(browse, refreshFolder, updateFeed);
        DockPanel.SetDock(itemToolbar, Dock.Top);
        itemPanel.Children.Add(itemToolbar);
        _fileListHeader.Children.Clear();
        _fileListHeader.ColumnDefinitions.Clear();
        AddFileListColumns(_fileListHeader, header: true);
        DockPanel.SetDock(_fileListHeaderScroll, Dock.Top);
        itemPanel.Children.Add(_fileListHeaderScroll);
        // As in Windows: the count and the folder on the left (they shorten), list and icons at the bottom right
        _location.Margin = new Avalonia.Thickness(0, 2, 0, 0);
        _location.VerticalAlignment = VerticalAlignment.Center;
        _listModeButton.Margin = _iconsModeButton.Margin = default;
        var footerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _fileListSummary, _location } };
        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(6, 0, 0, 0), Children = { _listModeButton, _iconsModeButton } };
        Grid.SetColumn(footerButtons, 1);
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Avalonia.Thickness(0, 6, 0, 0), Children = { footerText, footerButtons } };
        DockPanel.SetDock(footer, Dock.Bottom);
        itemPanel.Children.Add(footer);
        itemPanel.Children.Add(_items);

        var previewPanel = new DockPanel { Margin = new Avalonia.Thickness(6, 0, 12, 12), MinWidth = 220 };
        var previewTitle = new TextBlock { Text = "Vista previa", FontSize = 17, Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(previewTitle, Dock.Top);
        previewPanel.Children.Add(previewTitle);
        var previewAccent = CreateSecondaryAccentRule();
        DockPanel.SetDock(previewAccent, Dock.Top);
        previewPanel.Children.Add(previewAccent);
        _previewHost.Content = _preview;
        _previousPreviewMatchButton.Click += (_, _) => StepPreviewMatch(-1);
        _nextPreviewMatchButton.Click += (_, _) => StepPreviewMatch(1);
        MacIcons.Iconize(_previousPreviewMatchButton, "ChevronUp");
        MacIcons.Iconize(_nextPreviewMatchButton, "ChevronDown");
        MacIcons.Describe(_previousPreviewMatchButton, "Coincidencia anterior (⇧F3)");
        MacIcons.Describe(_nextPreviewMatchButton, "Siguiente coincidencia (F3)");
        MacIcons.Iconize(_previewFind.ToggleButton, "Magnify", withText: true);
        var matchBar = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Margin = new Avalonia.Thickness(0, 4, 0, 6) };
        matchBar.Children.Add(_previewFind.ToggleButton);
        matchBar.Children.Add(_previousPreviewMatchButton);
        matchBar.Children.Add(_nextPreviewMatchButton);
        matchBar.Children.Add(_previewMatchCount);
        DockPanel.SetDock(matchBar, Dock.Top);
        previewPanel.Children.Add(matchBar);
        DockPanel.SetDock(_previewFind.Row, Dock.Top);
        previewPanel.Children.Add(_previewFind.Row);
        var editBar = BuildInlineEditBar();
        DockPanel.SetDock(editBar, Dock.Top);
        previewPanel.Children.Add(editBar);
        var similarPanel = BuildSimilarPanel();
        DockPanel.SetDock(similarPanel, Dock.Bottom);
        previewPanel.Children.Add(similarPanel);
        previewPanel.Children.Add(_previewHost);

        var body = new Grid();
        _bodyGrid = body;
        _treePanel = treePanel;
        _itemPanel = itemPanel;
        _previewPanel = previewPanel;
        body.Children.Add(treePanel);
        _treeSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ShowsPreview = true };
        body.Children.Add(_treeSplitter);
        body.Children.Add(itemPanel);
        _previewSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ShowsPreview = true };
        // The split is saved as soon as a divider is released, not only when quitting (macOS may end the app at shutdown or logout)
        _treeSplitter.DragCompleted += (_, _) => Dispatcher.UIThread.Post(SaveWindowLayout, DispatcherPriority.Background);
        _previewSplitter.DragCompleted += (_, _) => Dispatcher.UIThread.Post(SaveWindowLayout, DispatcherPriority.Background);
        body.Children.Add(_previewSplitter);
        body.Children.Add(previewPanel);
        ApplyBodyLayout();

        var root = new DockPanel();
        if (!OperatingSystem.IsMacOS()) root.Children.Add(appMenu);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        var statusBar = new Border
        {
            Background = MacIcons.ChromeBrush,
            BorderBrush = MacIcons.DividerBrush,
            BorderThickness = new Avalonia.Thickness(0, 1, 0, 0),
            Padding = new Avalonia.Thickness(12, 4),
            Child = _status,
        };
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);
        DockPanel.SetDock(rail, Dock.Left);
        root.Children.Add(rail);
        body.Margin = new Avalonia.Thickness(0, 10, 0, 0);
        root.Children.Add(body);
        Content = root;
    }

    /// <summary>
    /// The bar above the list, as in Anaquel for Windows: moving around, the files and the documents; with a feed, its own buttons instead. The buttons
    /// of search results appear with text while they apply.
    /// </summary>
    private Control BuildItemToolbar(Button browse, Button refreshFolder, Button updateFeed)
    {
        ToolTip.SetTip(browse, "Ir a una carpeta");
        ToolTip.SetTip(_favoriteButton, "Añadir o quitar esta carpeta de Favoritos");
        ToolTip.SetTip(_summarizeSelectionButton, "Resumir con IA los ficheros seleccionados; el resumen se guarda en el Inbox");
        ToolTip.SetTip(_createPdfSelectionButton, "Crear un PDF de los ficheros seleccionados en el Inbox");
        ToolTip.SetTip(_ocrTextButton, "Reconocer el texto (OCR) de los PDF escaneados o imágenes seleccionados");
        ToolTip.SetTip(_translateSelectionButton, "Traducir al español los documentos seleccionados y guardar el resultado en el Inbox con el mismo formato (PDF con texto, también escaneados con OCR, html, txt y md; el resto, como PDF nuevo)");
        ToolTip.SetTip(_ocrPdfButton, "Crear en el Inbox un PDF con texto buscable a partir de los escaneados o imágenes seleccionados");
        ToolTip.SetTip(_organizePdfPagesButton, "Girar, reordenar o extraer páginas del PDF seleccionado");
        ToolTip.SetTip(_combinePdfButton, "Unir los PDF seleccionados en uno nuevo");
        ToolTip.SetTip(updateFeed, "Volver a descargar las entradas de esta fuente");
        ToolTip.SetTip(_fullArticleButton, "Descargar el artículo completo cuando el feed solo trae un resumen");
        ToolTip.SetTip(_summaryButton, "Resumen con IA, editable y guardable como .md");
        ToolTip.SetTip(_savePdfButton, "Crear el PDF del artículo en el Inbox");
        updateFeed.Content = "Actualizar feed";
        var openLink = new Button { Content = "Abrir el artículo original" };
        ToolTip.SetTip(openLink, "Abrir el artículo original en el navegador");
        openLink.Click += (_, _) => OpenSelectedFeedLink();
        _markReadButton.PropertyChanged += (_, change) =>
        {
            if (change.Property == Avalonia.Input.InputElement.IsEnabledProperty) openLink.IsEnabled = _markReadButton.IsEnabled;
        };
        openLink.IsEnabled = _markReadButton.IsEnabled;

        Button Icon(Button button, string icon, Func<string, string?>? iconFor = null)
        {
            button.Margin = default;
            return MacIcons.Iconize(button, icon, iconFor);
        }
        var files = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in new Control[]
                 {
                     Icon(_backButton, "ArrowLeft"), Icon(_forwardButton, "ArrowRight"), Icon(_upButton, "ArrowUp"), Icon(browse, "ArrowRightCircleOutline"),
                     Icon(refreshFolder, "Refresh"), MacIcons.Separator(),
                     Icon(_openButton, "OpenInNew"), Icon(_revealButton, "FolderOpenOutline"), Icon(_editInboxNoteButton, "PencilOutline"),
                     Icon(_moveToFolderButton, "FolderMove"), Icon(_copyToFolderButton, "ContentCopy"), Icon(_moveToInboxButton, "TrayArrowDown"),
                     Icon(_copyToInboxButton, "InboxArrowDown"),
                     Icon(_favoriteButton, "StarOutline", label => label.StartsWith('★') ? "Star" : null), Icon(_undoTransferButton, "Undo"),
                     MacIcons.Separator(),
                     Icon(_summarizeSelectionButton, "TextBoxCheckOutline"), Icon(_createPdfSelectionButton, "FilePdfBox"), Icon(_ocrTextButton, "TextRecognition"),
                     Icon(_translateSelectionButton, "Translate"), Icon(_ocrPdfButton, "FileSearchOutline"), Icon(_organizePdfPagesButton, "FileRotateRightOutline"),
                     Icon(_combinePdfButton, "FileMultipleOutline"),
                 })
            files.Children.Add(control);
        var feeds = new WrapPanel { Orientation = Orientation.Horizontal, IsVisible = false };
        foreach (var control in new Control[]
                 {
                     Icon(updateFeed, "Refresh"), MacIcons.Separator(),
                     Icon(_markReadButton, "EmailOpenOutline", label => label.Contains("no leída", StringComparison.Ordinal) ? "EmailOutline" : null),
                     Icon(_toggleReadFeedButton, "EyeOutline", label => label.StartsWith("Ocultar", StringComparison.Ordinal) ? "EyeOffOutline" : null),
                     MacIcons.Separator(),
                     Icon(_fullArticleButton, "FileDocumentPlusOutline"), Icon(_summaryButton, "TextBoxCheckOutline"), Icon(_translateButton, "Translate"),
                     Icon(_savePdfButton, "FilePdfBox"), Icon(openLink, "OpenInNew"),
                 })
            feeds.Children.Add(control);
        var results = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Avalonia.Thickness(6, 0, 0, 0) };
        foreach (var (button, icon) in new[] { (_goToResultFolderButton, "FolderArrowLeftOutline"), (_returnToSearchResultsButton, "FolderSearchOutline") })
        {
            button.Margin = default;
            MacIcons.Iconize(button, icon, withText: true);
            button.IsVisible = button.IsEnabled;
            button.PropertyChanged += (_, change) =>
            {
                if (change.Property == Avalonia.Input.InputElement.IsEnabledProperty) button.IsVisible = button.IsEnabled;
            };
            results.Children.Add(button);
        }
        void ShowFeedTools()
        {
            var feed = _tree.SelectedItem is TreeViewItem { Tag: FeedTag };
            feeds.IsVisible = feed;
            files.IsVisible = !feed;
        }
        _tree.SelectionChanged += (_, _) => ShowFeedTools();
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Avalonia.Thickness(0, 0, 0, 6) };
        bar.Children.Add(files);
        bar.Children.Add(feeds);
        bar.Children.Add(results);
        return bar;
    }

    /// <summary>The settings windows, in the order of the tabs of Configuración in Anaquel for Windows; null = a separator.</summary>
    private (string Title, Action Open)?[] SettingsEntries() =>
        AllSettingsEntries().ToArray();

    private (string Title, Action Open)?[] AllSettingsEntries() => new (string, Action)?[]
    {
        ("Generales…", () => _ = ConfigureGeneralSettingsAsync()),
        ("Inteligencia artificial…", () => _ = ConfigureAiAsync()),
        ("Audio: transcripción y resumen…", () => _ = ConfigureAudioAsync()),
        ("OCR Vision…", () => _ = ConfigureOcrAsync()),
        ("DEVONthink…", () => _ = ConfigureDevonthinkAsync()),
        ("Carpetas emparejadas…", () => _ = OpenFolderPairsWindowAsync()),
        ("Servidor de Scrinium…", () => _ = ConfigureVerifyServerAsync()),
        ("Bases por significado…", () => _ = ConfigureMeaningBasesAsync()),
        null,
        ("Apariencia…", () => _ = ConfigureThemeAsync()),
        ("Estilo de los Markdown…", () => _ = ConfigureMarkdownCssAsync()),
        ("Estilo de los artículos de feeds…", () => _ = ConfigureFeedStyleAsync()),
        ("Anotaciones PDF…", () => _ = ConfigurePdfAnnotationSettingsAsync()),
        ("Límites de extracción…", () => _ = ConfigureExtractionSettingsAsync()),
        null,
        ("Reglas automáticas…", () => _ = ConfigureAutoRulesAsync()),
        ("Archivo por fecha…", () => _ = ConfigureArchiveByDateAsync()),
    };

    /// <summary>The gear of the side rail: the list of settings, as a menu under the button.</summary>
    private void ShowSettingsMenu(Control anchor)
    {
        var menu = new ContextMenu { Placement = PlacementMode.RightEdgeAlignedBottom };
        foreach (var entry in SettingsEntries())
        {
            if (entry is null) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = entry.Value.Title };
            var open = entry.Value.Open;
            item.Click += (_, _) => open();
            menu.Items.Add(item);
        }
        menu.PlacementTarget = anchor;
        menu.Open(anchor);
    }

    /// <summary>The panes keep whatever size the person gives them; the window bounds them (before, the list was cut to 800 and the tree to 500).</summary>
    private const double MaxPaneWidth = 3000;

    private void ToggleVerticalLayout()
    {
        _config.VerticalLayout = !_config.VerticalLayout;
        ApplyBodyLayout();
        try { SaveConfig(synchronizeSharedProfile: false); }
        catch (Exception ex) { _status.Text = "No se pudo guardar la disposición: " + ex.Message; }
    }

    private void ApplyBodyLayout()
    {
        if (_bodyGrid is null || _treePanel is null || _itemPanel is null || _previewPanel is null ||
            _treeSplitter is null || _previewSplitter is null) return;

        var treeWidth = Math.Clamp(_config.TreePaneWidth, 190, MaxPaneWidth);
        var listWidth = Math.Clamp(_config.ListPaneWidth, 240, MaxPaneWidth);
        var star = new GridLength(1, GridUnitType.Star);
        var splitter = new GridLength(5, GridUnitType.Pixel);
        var grid = _bodyGrid;
        var placement = GetLayoutGridPlacement(_config.VerticalLayout);
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(treeWidth, GridUnitType.Pixel) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = splitter });
        Grid.SetColumn(_treePanel, placement.TreeColumn);
        Grid.SetRow(_treePanel, placement.TreeRow);
        Grid.SetColumn(_treeSplitter, placement.TreeSplitterColumn);
        Grid.SetRow(_treeSplitter, placement.TreeSplitterRow);
        if (_config.VerticalLayout)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = star });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(_config.ListPaneHeight, GridUnitType.Pixel) });
            grid.RowDefinitions.Add(new RowDefinition { Height = splitter });
            grid.RowDefinitions.Add(new RowDefinition { Height = star });
            Grid.SetRowSpan(_treePanel, placement.TreeRowSpan);
            Grid.SetRowSpan(_treeSplitter, placement.TreeSplitterRowSpan);
            Grid.SetColumn(_itemPanel, 2);
            Grid.SetRow(_itemPanel, 0);
            Grid.SetColumn(_previewSplitter, 2);
            Grid.SetRow(_previewSplitter, 1);
            Grid.SetColumn(_previewPanel, 2);
            Grid.SetRow(_previewPanel, 2);
            _previewSplitter.ResizeDirection = GridResizeDirection.Rows;
            _previewSplitter.Width = double.NaN;
            _previewSplitter.Height = 5;
            _previewSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            _previewSplitter.VerticalAlignment = VerticalAlignment.Center;
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(listWidth, GridUnitType.Pixel) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = splitter });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = star });
            Grid.SetRowSpan(_treePanel, placement.TreeRowSpan);
            Grid.SetRowSpan(_treeSplitter, placement.TreeSplitterRowSpan);
            Grid.SetColumn(_itemPanel, 2);
            Grid.SetRow(_itemPanel, 0);
            Grid.SetColumn(_previewSplitter, 3);
            Grid.SetRow(_previewSplitter, 0);
            Grid.SetColumn(_previewPanel, 4);
            Grid.SetRow(_previewPanel, 0);
            _previewSplitter.ResizeDirection = GridResizeDirection.Columns;
            _previewSplitter.Width = 5;
            _previewSplitter.Height = double.NaN;
            _previewSplitter.HorizontalAlignment = HorizontalAlignment.Center;
            _previewSplitter.VerticalAlignment = VerticalAlignment.Stretch;
        }
        _treeSplitter.ResizeDirection = GridResizeDirection.Columns;
        _treeSplitter.Width = 5;
        _treeSplitter.Height = double.NaN;
        _treeSplitter.HorizontalAlignment = HorizontalAlignment.Center;
        _treeSplitter.VerticalAlignment = VerticalAlignment.Stretch;
    }

    internal static LayoutGridPlacement GetLayoutGridPlacement(bool vertical) => vertical
        ? new LayoutGridPlacement(0, 0, 3, 1, 0, 3)
        : new LayoutGridPlacement(0, 0, 1, 1, 0, 1);

    private void ApplyStoredWindowLayout()
    {
        _config.WindowWidth = Math.Clamp(double.IsFinite(_config.WindowWidth) ? _config.WindowWidth : 1280, 980, 3000);
        _config.WindowHeight = Math.Clamp(double.IsFinite(_config.WindowHeight) ? _config.WindowHeight : 800, 600, 2200);
        _config.TreePaneWidth = Math.Clamp(double.IsFinite(_config.TreePaneWidth) ? _config.TreePaneWidth : 250, 190, MaxPaneWidth);
        if (_config.WindowLayoutVersion < 1)
        {
            // The previous default forced every file column to scroll in the initial three-pane window.
            // Upgrade only the old untouched default; preserve widths the user deliberately changed.
            if (_config.ListPaneWidth <= 330.1 && string.IsNullOrWhiteSpace(_config.ListColumnWidths))
                _config.ListPaneWidth = 490;
            _config.WindowLayoutVersion = 1;
        }
        _config.ListPaneWidth = Math.Clamp(double.IsFinite(_config.ListPaneWidth) ? _config.ListPaneWidth : 490, 240, MaxPaneWidth);
        _config.ListPaneHeight = Math.Clamp(double.IsFinite(_config.ListPaneHeight) ? _config.ListPaneHeight : 320, 180, MaxPaneWidth);
        Width = _config.WindowWidth;
        Height = _config.WindowHeight;
        if (_config.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void RestoreStoredWindowPosition()
    {
        if (WindowState != WindowState.Normal || _config.WindowX is null || _config.WindowY is null) return;
        try
        {
            var screens = Screens.All;
            if (screens.Count == 0) return;
            var position = MacWindowPositionPolicy.Restore(_config.WindowX, _config.WindowY, Width, Height,
                RenderScaling, screens.Select(screen => screen.WorkingArea).ToArray(), Screens.Primary?.WorkingArea);
            if (position is { } restored)
            {
                Position = restored;
                MacAppLog.Info($"Posición de ventana restaurada: ({restored.X}, {restored.Y}).");
            }
        }
        catch (Exception ex) { MacAppLog.Warn("No se pudo restaurar la posición de la ventana: " + ex.Message); }
    }

    private void SaveWindowLayout()
    {
        try
        {
            _config.WindowMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal)
            {
                if (double.IsFinite(Width) && Width >= 980) _config.WindowWidth = Math.Clamp(Width, 980, 3000);
                if (double.IsFinite(Height) && Height >= 600) _config.WindowHeight = Math.Clamp(Height, 600, 2200);
                _config.WindowX = Position.X;
                _config.WindowY = Position.Y;
            }
            if (_bodyGrid is { ColumnDefinitions.Count: >= 3 } grid)
            {
                var treeWidth = grid.ColumnDefinitions[0].ActualWidth;
                if (double.IsFinite(treeWidth) && treeWidth >= 190) _config.TreePaneWidth = Math.Clamp(treeWidth, 190, MaxPaneWidth);
                if (_config.VerticalLayout && grid.RowDefinitions.Count >= 3)
                {
                    var listHeight = grid.RowDefinitions[0].ActualHeight;
                    if (double.IsFinite(listHeight) && listHeight >= 180) _config.ListPaneHeight = Math.Clamp(listHeight, 180, MaxPaneWidth);
                }
                else
                {
                    var listWidth = grid.ColumnDefinitions[2].ActualWidth;
                    if (double.IsFinite(listWidth) && listWidth >= 240) _config.ListPaneWidth = Math.Clamp(listWidth, 240, MaxPaneWidth);
                }
            }
            SaveConfig(synchronizeSharedProfile: false);
        }
        catch (Exception ex) { Debug.WriteLine("No se pudo guardar la disposición de ventana: " + ex.Message); }
    }

    internal void HideToStatusItem()
    {
        SaveWindowLayout();
        Hide();
    }
}
