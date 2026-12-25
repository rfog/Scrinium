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

internal sealed partial class MainWindow : Window
{
    private const int MaxUndoOperations = 30;
    internal string DataDirectory => _dataDirectory;
    internal bool CloseToTray => _config.CloseToTray;
    private static readonly DataFormat<IReadOnlyList<string>> InternalPathFormat =
        DataFormat.CreateInProcessFormat<IReadOnlyList<string>>("anaquel-internal-paths");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _dataDirectory = GetDataDirectory();
    private readonly string _configPath;
    private string _indexDirectory;
    private string _inboxDirectory;
    private string? _inboxConfigStatus;
    private readonly TreeView _tree = new() { SelectionMode = SelectionMode.Single };
    private readonly Button _treeActionsButton = new() { Content = "Menú…", IsEnabled = false, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private Grid? _bodyGrid;
    private DockPanel? _treePanel;
    private DockPanel? _itemPanel;
    private DockPanel? _previewPanel;
    private GridSplitter? _treeSplitter;
    private GridSplitter? _previewSplitter;
    private TreeViewItem? _favoritesNode;
    private TreeViewItem? _savedSearchesNode;
    private readonly ListBox _items = CreateFileListControl();
    private ContextMenu? _fileItemContextMenu;
    private readonly Grid _fileListHeader = new() { Height = 28, Margin = new Avalonia.Thickness(6, 0, 6, 0) };
    private readonly ScrollViewer _fileListHeaderScroll = new();
    private ScrollViewer? _itemsScrollViewer;
    private readonly TextBox _query = new() { PlaceholderText = "Buscar en el contenido y los nombres…", MinWidth = 320 };
    private readonly ComboBox _scopeSearch = new() { MinWidth = 145, IsEnabled = false, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly TextBlock _status = new() { Text = "Añade una carpeta para empezar." };
    private readonly TextBlock _location = new() { TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly Button _markReadButton = new() { Content = "Marcar como leída", IsEnabled = false };
    private readonly Button _toggleReadFeedButton = new() { Content = "Mostrar leídas", IsEnabled = false };
    private readonly Button _fullArticleButton = new() { Content = "Descargar artículo completo", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _savePdfButton = new() { Content = "Guardar PDF", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _summaryButton = new() { Content = "Resumir", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _translateButton = new() { Content = "Traducir", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _askSelectionButton = new() { Content = "Preguntar a la selección…", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _askAllDocumentsButton = new() { Content = "Preguntar a documentos…", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private AskDocumentsWindow? _askAllDocumentsWindow;
    private readonly Button _translateSelectionButton = new() { Content = "Traducir selección", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _summarizeSelectionButton = new() { Content = "Resumir selección", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _createPdfSelectionButton = new() { Content = "Crear PDF de selección", Margin = new Avalonia.Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _goToResultFolderButton = new() { Content = "Ir a la carpeta", IsEnabled = false };
    private readonly Button _returnToSearchResultsButton = new() { Content = "Volver a resultados", IsEnabled = false };
    private readonly Button _updateIndexButton = new() { Content = "Actualizar índice", Margin = new Avalonia.Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _rebuildIndexButton = new() { Content = "Reconstruir índice…", Margin = new Avalonia.Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _updateAllIndexesButton = new() { Content = "Actualizar todos", Margin = new Avalonia.Thickness(0, 0, 8, 0) };
    private readonly Button _removeFeedButton = new() { Content = "Quitar feed", Margin = new Avalonia.Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _removeBaseButton = new() { Content = "Quitar base", Margin = new Avalonia.Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _editFeedButton = new() { Content = "Editar feed", Margin = new Avalonia.Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _indexSettingsButton = new() { Content = "Opciones índice…", Margin = new Avalonia.Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _backButton = new() { Content = "Atrás", IsEnabled = false };
    private readonly Button _forwardButton = new() { Content = "Adelante", IsEnabled = false };
    private readonly Button _upButton = new() { Content = "Subir", IsEnabled = false };
    private readonly Button _annotatePdfButton = new() { Content = "Anotar PDF", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _notesBrowserButton = new() { Content = "Anotaciones", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _verifyButton = new() { Content = "Verificar", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _duplicatesButton = new() { Content = "Duplicados", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _macJunkButton = new() { Content = "Basura de macOS", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _revealButton = new() { Content = "Mostrar en Finder", IsEnabled = false };
    private readonly Button _openButton = new() { Content = "Abrir", IsEnabled = false };
    private readonly Button _organizePdfPagesButton = new() { Content = "Organizar páginas PDF", IsEnabled = false };
    private readonly Button _combinePdfButton = new() { Content = "Unir PDF…", IsEnabled = false };
    private readonly Button _listModeButton = MacIcons.Create("FormatListBulleted", "Lista", "Columnas: nombre, fecha, tipo y tamaño");
    private readonly Button _iconsModeButton = MacIcons.Create("ViewGrid", "Iconos", "Los PDF muestran su primera página y los ePub su portada");
    private readonly Button _ocrTextButton = new() { Content = "Reconocer OCR", IsEnabled = false };
    private readonly Button _ocrPdfButton = new() { Content = "Crear PDF con texto", IsEnabled = false };
    private readonly Button _runRulesButton = new() { Content = "Aplicar reglas…", IsEnabled = false };
    private readonly Button _copyToInboxButton = new() { Content = "Copiar a Inbox", IsEnabled = false };
    private readonly Button _moveToInboxButton = new() { Content = "Mover a Inbox", IsEnabled = false };
    private readonly Button _undoTransferButton = new() { Content = "Deshacer última operación", IsEnabled = false };
    private readonly Button _editInboxNoteButton = new() { Content = "Editar texto", IsEnabled = false };
    private readonly Button _copyToFolderButton = new() { Content = "Copiar a carpeta…", IsEnabled = false };
    private readonly Button _moveToFolderButton = new() { Content = "Mover a carpeta…", IsEnabled = false };
    private readonly Button _createInboxFolderButton = new() { Content = "Nueva carpeta Inbox…" };
    private readonly Button _favoriteButton = new() { Content = "☆ Favorito", IsEnabled = false, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _removeSavedSearchButton = new() { Content = "Quitar búsqueda", IsEnabled = false, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _renameSavedSearchButton = new() { Content = "Renombrar búsqueda…", IsEnabled = false, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        BorderThickness = new Avalonia.Thickness(0),
    };
    private readonly Button _previousPreviewMatchButton = new() { Content = "Anterior", IsVisible = false, IsEnabled = false };
    private readonly Button _nextPreviewMatchButton = new() { Content = "Siguiente", IsVisible = false, IsEnabled = false };
    private readonly TextBlock _previewMatchCount = new() { IsVisible = false, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly ContentControl _previewHost = new();
    private Bitmap? _imagePreviewBitmap;
    private readonly TextBlock _fileListSummary = new()
    {
        IsVisible = false,
        Opacity = 0.72,
        Margin = new Avalonia.Thickness(2, 0, 2, 0),
        FontSize = 12,
        TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
    };
    private Avalonia.Controls.NativeWebView? _feedWebView;
    private Avalonia.Controls.NativeWebView? _localHtmlWebView;
    private string? _feedWebViewPendingHtml;
    private string? _localHtmlWebViewPendingHtml;
    private bool _feedImagesEnabled = true;
    private string? _feedImagesConsentEntryKey;
    private readonly SearchService _search = new();
    private readonly ExtractorRegistry _extractors;
    private readonly FolderIndexer _indexer;
    private readonly MacVisionOcrProvider _ocrProvider;
    private readonly MacPasteboardSnapshotService _pasteboardSnapshotService;
    private Task? _shutdownCleanupTask;
    private Task? _screenCaptureTask;
    private CancellationTokenSource? _screenCaptureCancellation;
    private CancellationTokenSource? _officePreviewCancellation;
    private CancellationTokenSource? _imagePreviewCancellation;
    private CancellationTokenSource? _fullArticleCancellation;
    private string? _fullArticleEntryId;
    private readonly Button _ocrToggleButton = new() { Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _audioButton = new() { Content = "Audio…", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _audioSettingsButton = new() { Content = "Configurar audio…", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _generalSettingsButton = new() { Content = "Ajustes…", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly Button _translatorButton = new() { Content = "Traductor ePub", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
    private readonly HttpClient _feedHttp = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
    private readonly MacKeychainSecretStore _aiSecrets = new();
    private readonly FeedReader _feedReader;
    private readonly Dictionary<string, IReadOnlyList<FeedEntry>> _feedEntryCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _lastFeedLoadErrors = Array.Empty<string>();
    private readonly ChromiumPdfRenderer _pdfRenderer;
    private ReadStateStore _readState;

    private ReadStateStore OpenReadState() => FeedReadStates.Open(_dataDirectory, _machineSettings.SharedFolder);
    private MacConfig _config;
    private MacMachineSettings _machineSettings = new();
    private readonly MacWindowStatePolicy _windowStatePolicy = new();
    private MacGlobalHotKeyService? _globalHotKeys;
    private string? _configLoadError;
    private string? _sharedProfileStatus;
    private string? _sharedProfileFingerprint;
    /// <summary>The shared settings as this Mac last read or wrote them: the base of the per-field merge when saving (see <see cref="SharedProfileMerge"/>).</summary>
    private JsonObject? _sharedBaseline;
    private bool _suspendSharedWrite;
    private bool _sharedWriteFailed;
    private bool _showReadFeedEntries;

    /// <summary>
    /// Entries that were unread when the feed was opened: they stay in the list after being read (shown as read) until another feed, folder or
    /// reload, so the list does not jump while reading. «Ocultar leídas» hides them at once.
    /// </summary>
    private HashSet<string> _feedEntriesShownUnread = new(StringComparer.Ordinal);
    private bool _systemCaptureBusy;
    private MenuItem? _feedPdfProfileMenu;
    private MenuItem? _saveFeedFavoriteMenuItem;
    private MenuItem? _feedImagesMenuItem;
    private MenuItem? _askDocumentsMenuItem;
    private MenuItem? _reloadSharedProfileMenuItem;
    private Menu? _applicationMenu;
    private readonly List<(MenuItem Source, EventHandler<Avalonia.AvaloniaPropertyChangedEventArgs> Handler)> _nativeMenuObservers = new();
    private readonly List<Action> _nativeMenuSynchronizers = new();
    private MacSharedProfileWatcher? _sharedProfileWatcher;
    private readonly MacCurrentFolderWatcher _currentFolderWatcher = new();
    private CancellationTokenSource? _folderListLoadCts;
    private string? _listedFolderPath;
    private DispatcherTimer? _generatedIndexRefreshTimer;
    private readonly HashSet<string> _pendingGeneratedIndexPaths = new(PathSemantics.Comparer);
    private CancellationTokenSource? _searchCancellation;
    private MacInboxFolderWatcher? _inboxFolderWatcher;
    private InboxArrivals? _arrivals;
    private readonly DeriveJobRunner _deriveRunner = new();
    private List<SearchTarget> _lastTargets = new();
    private IReadOnlyList<string> _lastSearchTerms = Array.Empty<string>();
    private IReadOnlyList<(int Offset, int Length)> _previewMatches = Array.Empty<(int Offset, int Length)>();
    private int _previewMatchIndex = -1;
    private PreviewFindBar _previewFind = null!; // created in BuildLayout

    /// <summary>The version as the person knows it (0.2.0), from the version set in the project.</summary>
    internal static string AppVersionText
    {
        get
        {
            var version = typeof(MainWindow).Assembly.GetName().Version;
            return version is null ? "" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
    }
    private ReadingPositionStore? _pdfPositions;
    private ReadingPositionStore PdfPositions => _pdfPositions ??= new ReadingPositionStore(() => _inboxDirectory, () => _machineSettings.SharedFolder, _dataDirectory);
    private DocRelationStore? _relations;
    private DocRelationStore Relations => _relations ??= new DocRelationStore(() => _inboxDirectory, () => _machineSettings.SharedFolder,
        () => _machineSettings.Roots, _dataDirectory);

    /// <summary>Records in the background that <paramref name="derived"/> was made from <paramref name="origin"/> (see <see cref="DocRelationStore"/>).</summary>
    private void Relate(string derived, string origin, string kind) => _ = Task.Run(() => Relations.Add(derived, origin, kind));

    /// <summary>Files that moved, were renamed or went to the Trash: the reading position of the Inbox PDFs follows them (or is dropped).</summary>
    private void NotePathsMoved(IEnumerable<(string From, string To)> items)
    {
        var list = items.ToList();
        NoteChanges(list, moved: true);
        if (list.Count > 0) _ = Task.Run(() => { PdfPositions.Moved(list); Relations.Moved(list); });
    }

    /// <summary>What was moved or copied, item by item, for «Verificar cambios»: the index refresh is only told the folder where it landed.</summary>
    private void NoteChanges(IEnumerable<(string From, string To)> items, bool moved)
    {
        var list = items.Select(item => new KeyValuePair<string, string>(item.From, item.To)).ToList();
        if (list.Count == 0) return;
        if (moved) _ = Task.Run(() => NoteOriginalsMoved(list));
        if (Catalog.Journal is { } journal) _ = Task.Run(() => journal.Note(list, moved));
    }
    private string _lastFolderPrefix = "";
    /// <summary>The files and folders of the last «Solo lo seleccionado» search (relative to its base), so asking the results or returning to them searches the same.</summary>
    private SelectionScope? _lastSelectionScope;
    private SelectionScope? _pendingSelectionScope;
    private readonly Stack<FolderLocation> _backHistory = new();
    private readonly Stack<FolderLocation> _forwardHistory = new();
    private IReadOnlyList<FeedEntry> _loadedFeedEntries = Array.Empty<FeedEntry>();
    private ObservableCollection<FeedListItem> _feedItems = new();
    private string? _currentFolderPath;
    private bool _showingFavoritesRoot;
    private IAsyncDataTransfer? _appFileClipboard;
    private string[] _appFileClipboardPaths = Array.Empty<string>();
    private readonly MacStorageItemLease _appFileClipboardItems = new();
    private bool _appFileClipboardMove;
    private IndexDefinition? _currentDefinition;
    private string? _searchOriginFolder;
    private IndexDefinition? _searchOriginDefinition;
    private int _searchOriginScope;
    private string? _searchOriginGroup;
    private bool _hasSearchOrigin;
    private MenuItem? _goToResultContextItem;
    private MenuItem? _editInboxOfficeContextItem;
    private MenuItem? _editInboxNoteContextItem;
    private NameSearchWindow? _nameSearchWindow;
    private int _previewVersion;
    private readonly Stack<TransferHistoryEntry> _moveHistory = new();
    private bool _undoInProgress;
    private readonly List<AudioWindow> _audioWindows = new();
    private CancellationTokenSource? _updateAllIndexesCts;
    /// <summary>The indexes of this Mac (see <see cref="IndexCatalog"/>): where each is kept, how it is updated, searched and read.</summary>
    private IndexCatalog Catalog => _catalog ??= new IndexCatalog(() => GetSearchIndexDefinitions(), () => _indexDirectory, _indexer, _extractors, () => _inboxDirectory)
    {
        Thumbnails = new ThumbnailMaker(new MacThumbnailRenderer(_dataDirectory)),
        ThumbnailsAutomatic = () => _config.Thumbnails,
        Journal = OwnChanges.Journal = new ChangeJournal(_dataDirectory, () => _machineSettings.SharedFolder, () => _machineSettings.Roots,
            () => _config.Bases.Select(definition => definition.BaseRoot).Append(_inboxDirectory), IsLocalBase),
    };
    private IndexCatalog? _catalog;
    private SemaphoreSlim _indexUpdateLock => Catalog.UpdateLock;
    private PointerPressedEventArgs? _dragPress;
    private bool _treeContextMenuPending;
    private Avalonia.Point _dragStart;
    private IReadOnlyList<string> _dragPaths = Array.Empty<string>();
    private bool _internalDropHandledDuringDrag;
    private Control? _dropHighlight;
    private TreeViewItem? _dragHoverNode;
    private DispatcherTimer? _dragExpandTimer;
    private CancellationTokenSource? _feedLoadCts;
    private CancellationTokenSource? _feedTranslationCancellation;
    private readonly Dictionary<string, FeedTranslation> _feedTranslations = new(StringComparer.Ordinal);
    private CancellationTokenSource? _updateIndexCts;
    private CancellationTokenSource? _externalOfficeEditCts;
    private CancellationTokenSource? _documentTranslationCts;
    private CancellationTokenSource? _documentSummaryCts;

    public MainWindow()
    {
        MacAppLog.Info("MainWindow: inicio del constructor.");
        Title = "Scrinium " + AppVersionText; // the version in the title bar (Anaquel 1.24.2)
        Width = 1280;
        Height = 800;
        MinWidth = 900;
        MinHeight = 560;
        _configPath = Path.Combine(_dataDirectory, "config.json");
        Directory.CreateDirectory(_dataDirectory);
        _config = NormalizeConfigShape(LoadConfig());
        MacAppLog.Info("MainWindow: configuración sintética cargada.");
        _config.Theme ??= new MacThemeSettings();
        _config.Theme = MacThemeSettingsService.Normalize(_config.Theme);
        MacThemeSettingsService.Apply(_config.Theme);
        NormalizeShortcutSettings(_config);
        _config.Bases ??= new List<IndexDefinition>();
        _config.WatchFolder ??= string.Empty;
        _config.InboxDirectory ??= string.Empty;
        _config.PdfAnnotations ??= new MacPdfAnnotationSettings();
        var defaultInbox = Path.Combine(_dataDirectory, "Inbox");
        Directory.CreateDirectory(defaultInbox);
        var configuredInbox = ResolveInboxDirectory(_config.InboxDirectory);
        var inboxError = InboxStorageService.Validate(configuredInbox, defaultInbox, _dataDirectory,
            ResolveIndexDirectory(_config.IndexDirectory), _config.Bases.Select(definition => definition.BaseRoot), _config.WatchFolder, null);
        if (inboxError is null) _inboxDirectory = configuredInbox;
        else
        {
            _inboxDirectory = defaultInbox;
            _config.InboxDirectory = string.Empty;
            _inboxConfigStatus = "La ruta personalizada del Inbox no es válida; se usará la ubicación local por defecto. " + inboxError;
        }
        _pdfRenderer = new ChromiumPdfRenderer(Path.Combine(_dataDirectory, "Temp"));
        Directory.CreateDirectory(_dataDirectory);
        Directory.CreateDirectory(_inboxDirectory);
        _feedReader = new FeedReader(_feedHttp);
        _windowStatePolicy.Observe(WindowState);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == Window.WindowStateProperty) _windowStatePolicy.Observe(WindowState);
        };
        _config.IndexDirectory ??= string.Empty;
        ApplyStoredWindowLayout();
        Opened += (_, _) => RestoreStoredWindowPosition();
        _indexDirectory = ResolveIndexDirectory(_config.IndexDirectory);
        Directory.CreateDirectory(_indexDirectory);
        _config.Audio ??= new AudioSettings();
        _config.Extraction ??= new ExtractionSettings();
        _config.RecentFolders ??= new List<string>();
        ApplyExtractionSettings(_config.Extraction);
        _extractors = ExtractorRegistry.CreateDefault(new ITextExtractor[]
        {
            new MacLegacyWordTextExtractor(_dataDirectory),
            new MacLegacyOfficeTextExtractor(_dataDirectory),
        });
        _indexer = new FolderIndexer(_extractors);
        _indexer.CloudPlaceholderDetector = new MacCloudPlaceholderDetector(_dataDirectory).Find;
        _config.AiTaskModels ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _config.AiProviderModels ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _config.AiProvider ??= LlmClientFactory.LmStudio;
        _config.AiModel ??= string.Empty;
        _config.AiProviderModels.TryAdd(_config.AiProvider, _config.AiModel ?? string.Empty);
        Topmost = _config.AlwaysOnTop;
        _machineSettings = SharedProfileService.LoadMachine(_dataDirectory);
        LaminaText.Log = MacAppLog.Warn;
        LaminaText.Enabled = _machineSettings.LaminaPdfText;
        _pasteboardSnapshotService = new MacPasteboardSnapshotService(_dataDirectory);
        _machineSettings.Roots["Inbox"] = _inboxDirectory;
        LoadSharedProfile();
        ConfigureSharedProfileWatcher();
        _readState = OpenReadState();
        if (_inboxConfigStatus is not null && _sharedProfileStatus is null) _sharedProfileStatus = _inboxConfigStatus;
        _ocrProvider = new MacVisionOcrProvider(_dataDirectory)
        {
            Enabled = _config.OcrEnabled,
            Spanish = _config.OcrSpanish,
            English = _config.OcrEnglish,
            French = _config.OcrFrench,
            Active = MacOcrLanguages.Effective(_config.OcrActive, _config.OcrSpanish, _config.OcrEnglish, _config.OcrFrench),
            MaxPages = _config.OcrMaxPages,
            RenderWidth = _config.OcrRenderWidth,
            ScanThickness = _config.ScanThickness,
            ScanBackground = _config.ScanBackground,
            ScanRemoveSpecks = _config.ScanRemoveSpecks,
            CanReadSource = CanCopyManagedSource,
        };
        ExtractionServices.Ocr = _ocrProvider;
        ExtractionServices.Handwriting = new HandwritingStore(Path.Combine(_dataDirectory, "Manuscritos"));
        var pendingMoves = _config.PendingMoves;
        var restorablePendingMoves = new bool[pendingMoves.Count];
        for (var i = 0; i < pendingMoves.Count; i++)
        {
            var record = pendingMoves[i];
            var chainedToRestorableNewerMove = i > 0 && IsChainedPendingMove(record, pendingMoves[i - 1], restorablePendingMoves[i - 1]);
            restorablePendingMoves[i] = (record.IsCopy ? CanRestoreCopy(record.Destination) : CanRestoreMove(record.Source, record.Destination)) ||
                                         (!record.IsCopy && chainedToRestorableNewerMove);
        }
        var restoredHistory = BuildRestorableTransferHistory(pendingMoves, restorablePendingMoves);
        var recentHistory = KeepRecentHistory(restoredHistory, MaxUndoOperations);
        for (var i = recentHistory.Count - 1; i >= 0; i--) _moveHistory.Push(recentHistory[i]);
        _undoTransferButton.IsEnabled = _moveHistory.Count > 0;
        BuildLayout();
        InitIndexDaily();
        MacAppLog.Info("MainWindow: diseño construido.");
        UpdateShortcutTooltips();
        _globalHotKeys = new MacGlobalHotKeyService(HandleGlobalHotKey,
            _machineSettings.ToggleWindowHotKey, _machineSettings.QuickCaptureHotKey, _machineSettings.ScreenshotHotKey, _machineSettings.OpenFinderHotKey);
        if (_globalHotKeys.RegistrationErrors.Count > 0)
            _status.Text = "Atajos globales: " + string.Join(" ", _globalHotKeys.RegistrationErrors);
        else if (App.InstanceService is { ActivationAvailable: false })
            _status.Text = "La instancia única está protegida; este entorno no permite activar la ventana desde otro proceso.";
        _tree.SelectionChanged += async (_, e) =>
        {
            // The tree cannot tell a row of a large level that is out of view, and it would come back still marked
            foreach (var item in e.RemovedItems.OfType<TreeViewItem>()) item.IsSelected = false;
            await OnTreeSelectionChangedAsync();
        };
        _treeActionsButton.Click += (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem selected)
                QueueTreeContextMenu(selected, DispatcherPriority.Background);
        };
        RefreshTree();
        MacAppLog.Info("MainWindow: árbol actualizado.");
        if (_configLoadError is not null) _status.Text = _configLoadError;
        else if (_machineSettings.LoadError is not null) _status.Text = _machineSettings.LoadError;
        else if (_sharedProfileStatus is not null) _status.Text = _sharedProfileStatus;
        _items.SelectionChanged += async (_, _) =>
        {
            if (_fullArticleCancellation is not null &&
                (_items.SelectedItem is not FeedListItem selectedFeed || selectedFeed.Entry.Id != _fullArticleEntryId))
                _fullArticleCancellation.Cancel();
            UpdateFileListSummary();
            if (_tree.SelectedItem is not TreeViewItem { Tag: FeedTag }) _toggleReadFeedButton.IsEnabled = false;
            if (_saveFeedFavoriteMenuItem is not null)
                _saveFeedFavoriteMenuItem.IsEnabled = _items.SelectedItem is FeedListItem feedItem && !string.IsNullOrWhiteSpace(feedItem.Entry.ContentHtml);
            var isSearchHit = _items.SelectedItem is SearchHit;
            _askSelectionButton.IsEnabled = GetSelectedCopyPaths().Any(path => File.Exists(path) &&
                GetSearchIndexDefinitions().Any(baseDefinition => IsWithinRoot(path, baseDefinition.BaseRoot)));
            _translateSelectionButton.IsEnabled = GetSelectedCopyPaths().Any(path => File.Exists(path) &&
                GetSearchIndexDefinitions().Any(baseDefinition => IsWithinRoot(path, baseDefinition.BaseRoot)));
            _summarizeSelectionButton.IsEnabled = _translateSelectionButton.IsEnabled;
            _createPdfSelectionButton.IsEnabled = GetSelectedCopyPaths().Any(CanCreatePdfFromPath);
            _goToResultFolderButton.IsEnabled = isSearchHit;
            if (_goToResultContextItem is not null) _goToResultContextItem.IsEnabled = isSearchHit;
            await ShowSelectedPreviewAsync();
        };
        _items.PropertyChanged += (_, change) =>
        {
            if (change.Property == ItemsControl.ItemsSourceProperty) UpdateFileListSummary();
        };
        _items.DoubleTapped += (_, e) => OnItemDoubleTapped(e);
        ConfigureInboxRuleWatcher();
        ConfigureInboxFolderWatcher();
        ConfigureFolderSync();
        _currentFolderWatcher.FolderChanged += path => Dispatcher.UIThread.Post(() =>
        {
            if (!string.IsNullOrWhiteSpace(_currentFolderPath) && !string.IsNullOrWhiteSpace(path) &&
                PathsEqual(_currentFolderPath, path) && _items.ItemsSource is IEnumerable<FileEntry>)
                _ = ShowCurrentFolderAsync();
        });
        Closed += (_, _) =>
        {
            SaveInlineEditorDraftOnExit();
            _ = CleanupAfterWindowClosedAsync();
        };
        MacAppLog.Info("MainWindow: constructor terminado.");
    }

    private Task CleanupAfterWindowClosedAsync() =>
        _shutdownCleanupTask ??= CleanupAfterWindowClosedCoreAsync();

    private async Task CleanupAfterWindowClosedCoreAsync()
    {
        static MacShutdownCleanupStep Sync(string name, Action action) =>
            new(name, () => { action(); return ValueTask.CompletedTask; });

        MacAppLog.Info("Cierre: liberando recursos de la ventana principal.");
        try
        {
            await MacShutdownCleanup.RunAsync(new[]
            {
                Sync("guardar disposición de ventana", SaveWindowLayout),
                Sync("cancelar captura de pantalla", () => _screenCaptureCancellation?.Cancel()),
                new MacShutdownCleanupStep("esperar cierre de captura de pantalla", async () =>
                {
                    if (_screenCaptureTask is not null) await _screenCaptureTask.ConfigureAwait(true);
                }),
                Sync("cancelar búsqueda", () => { _searchCancellation?.Cancel(); _searchCancellation = null; }),
                Sync("parar las carpetas emparejadas", () => _folderSync?.Dispose()),
                Sync("cancelar carga de carpeta", () => _folderListLoadCts?.Cancel()),
                Sync("cancelar vista de imagen", () => _imagePreviewCancellation?.Cancel()),
                Sync("liberar vista de imagen", () => { _imagePreviewBitmap?.Dispose(); _imagePreviewBitmap = null; }),
                Sync("cancelar los trabajos de la cola", _backgroundJobs.CancelAll),
                Sync("cancelar vista Office", () => _officePreviewCancellation?.Cancel()),
                Sync("cancelar descarga de artículo", () => _fullArticleCancellation?.Cancel()),
                Sync("cancelar actualización de índices", () => _updateAllIndexesCts?.Cancel()),
                Sync("cancelar actualización de índice", () => _updateIndexCts?.Cancel()),
                Sync("cancelar edición externa", () => _externalOfficeEditCts?.Cancel()),
                Sync("cancelar traducción de documentos", () => _documentTranslationCts?.Cancel()),
                Sync("cancelar lectura de manuscritos", () => _handwritingCts?.Cancel()),
                Sync("cancelar resumen de documentos", () => _documentSummaryCts?.Cancel()),
                Sync("cancelar carga de feed", () => _feedLoadCts?.Cancel()),
                Sync("cancelar traducción de feed", () => _feedTranslationCancellation?.Cancel()),
                Sync("liberar atajos globales", () => _globalHotKeys?.Dispose()),
                Sync("liberar observador de llegadas al Inbox", () => _arrivals?.Dispose()),
                Sync("liberar observador de configuración compartida", () => _sharedProfileWatcher?.Dispose()),
                Sync("detener actualización de archivos generados", () => _generatedIndexRefreshTimer?.Stop()),
                Sync("limpiar rutas generadas pendientes", () => _pendingGeneratedIndexPaths.Clear()),
                Sync("liberar observador de carpeta Inbox", () => _inboxFolderWatcher?.Dispose()),
                Sync("liberar observador de carpeta actual", () => _currentFolderWatcher.Dispose()),
                Sync("cerrar cliente de feeds", () => _feedHttp.Dispose()),
                new MacShutdownCleanupStep("cerrar renderizador PDF", _pdfRenderer.DisposeAsync),
            }, (name, exception) => MacAppLog.Error($"Falló la limpieza al cerrar ({name}): {exception}"));
        }
        catch (Exception exception)
        {
            // Protect the Avalonia Closed event from unexpected cleanup enumeration or scheduling failures.
            MacAppLog.Error("Falló la limpieza al cerrar ScriniumMac: " + exception);
        }
        MacAppLog.Info("Cierre: limpieza de recursos terminada.");
    }

    internal void ReportUnhandledUiException(Exception exception)
    {
        _status.Text = "Una acción encontró un error inesperado. Scrinium sigue abierto; consulta Herramientas → Ver registro para ver los detalles.";
    }

    private static string GetDataDirectory()
    {
        var overridePath = Environment.GetEnvironmentVariable("SCRINIUM_MAC_DATA_DIR");
        return string.IsNullOrWhiteSpace(overridePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Scrinium")
            : Path.GetFullPath(overridePath);
    }

    /// <summary>An audio window is processing, or the queue has work: quitting asks first.</summary>
    internal bool HasWorkInProgress => _audioWindows.Any(window => window.IsBusy) || _backgroundJobs.Pending > 0;

    internal async Task<bool> PrepareForApplicationExitAsync(bool userInitiated)
    {
        var windows = _audioWindows.ToArray();
        if (MacAppQuitPolicy.ShouldConfirm(userInitiated, HasWorkInProgress))
        {
            BringToFront();
            if (await new AppQuitConfirmationDialog(windows.Any(window => window.IsBusy), _backgroundJobs.Pending).ShowDialog<bool>(this) != true) return false;
        }
        foreach (var window in windows) await window.StopForApplicationExitAsync();
        await CleanupAfterWindowClosedAsync();
        return true;
    }

    private void SaveConfig(bool synchronizeSharedProfile = true)
    {
        if (_configLoadError is not null)
        {
            _status.Text = _configLoadError;
            return;
        }
        MacConfigStore.Write(_configPath, JsonSerializer.Serialize(_config, JsonOptions));
        SaveLocalBases();
        if (!synchronizeSharedProfile) return;
        _sharedWriteFailed = false;
        if (_suspendSharedWrite || string.IsNullOrWhiteSpace(_machineSettings.SharedFolder)) return;
        try
        {
            var sharedFolderError = MacWritableFolderPolicy.ValidateOutput(_machineSettings.SharedFolder);
            if (sharedFolderError is not null) throw new InvalidOperationException("Carpeta compartida no válida: " + sharedFolderError);
            var shared = CaptureSharedProfile();
            var fingerprint = SharedProfileService.WriteMerged(
                _machineSettings.SharedFolder, _machineSettings.Roots, shared, _sharedProfileFingerprint, _sharedBaseline, out var tookOthers);
            _sharedBaseline = SharedProfileService.Snapshot(_machineSettings.Roots, shared);
            // With another computer's values kept in the file, the old revision stays so the menu still offers to load them
            if (!tookOthers) _sharedProfileFingerprint = fingerprint;
        }
        catch (Exception ex) { _sharedWriteFailed = true; _sharedProfileStatus = "Se guardó la configuración local, pero no la compartida: " + ex.Message; _status.Text = _sharedProfileStatus; }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _tree.IsEnabled = !busy;
        _query.IsEnabled = !busy;
        if (status is not null) _status.Text = status;
    }

    private sealed record FolderTag(
        string Path,
        IndexDefinition? Definition,
        IReadOnlyList<string>? Subdirectories,
        bool HasSubdirectories);
    private sealed record FolderLocation(string? Path, IndexDefinition? Definition, bool IsFavoritesRoot = false);
    private sealed record FeedTag(FeedSource? Source, bool IsAll);
    private sealed record FavoriteRootTag();
    private sealed record SavedSearchRootTag();
    private sealed record SavedSearchTag(SavedSearch Search);
    private sealed record FeedListItem(FeedEntry Entry, bool IsRead)
    {
        public string SearchText => Entry.Title;
    }

    internal enum FileSortKey { Name, Modified, Type, Size }

    internal sealed record LayoutGridPlacement(int TreeColumn, int TreeRow, int TreeRowSpan,
        int TreeSplitterColumn, int TreeSplitterRow, int TreeSplitterRowSpan);

    internal sealed record FileEntry(string Name, string FullPath, bool IsDirectory, string Details, DateTime Modified, long Size, string Type)
    {
        public string SearchText => Name;

        public string ModifiedText => Modified == DateTime.MinValue
            ? string.Empty
            : Modified.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
        public string SizeText => IsDirectory ? string.Empty : FormatSize(Size);

        public static FileEntry Directory(string path)
        {
            var info = new DirectoryInfo(path);
            var exists = ReadMetadata(() => info.Exists, false);
            var modified = exists ? ReadMetadata(() => info.LastWriteTime, DateTime.MinValue) : DateTime.MinValue;
            return new FileEntry(info.Name, path, true, "Carpeta", modified, 0, "");
        }
        public static FileEntry File(string path)
        {
            var info = new FileInfo(path);
            var exists = ReadMetadata(() => info.Exists, false);
            var modified = exists ? ReadMetadata(() => info.LastWriteTime, DateTime.MinValue) : DateTime.MinValue;
            var size = exists ? ReadMetadata(() => info.Length, 0L) : 0L;
            var details = modified == DateTime.MinValue
                ? FormatSize(size)
                : $"{modified.ToLocalTime():g} · {FormatSize(size)}";
            return new FileEntry(info.Name, path, false, details, modified, size, info.Extension);
        }

        private static T ReadMetadata<T>(Func<T> read, T fallback)
        {
            try { return read(); }
            catch (Exception) { return fallback; }
        }

        internal static string FormatSize(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024
            ? $"{bytes / 1024.0:0.#} KB" : bytes < 1024L * 1024 * 1024 ? $"{bytes / 1048576.0:0.#} MB" : $"{bytes / 1073741824.0:0.##} GB";
    }

    /// <summary>The place and size of a web window, to open it again the same way.</summary>
    internal sealed class MacWindowPlace
    {
        public int X { get; set; }
        public int Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
    }

    private sealed class MacConfig
    {
        public FileSortKey SortKey { get; set; } = FileSortKey.Name;
        public bool SortDescending { get; set; }
        public string ViewMode { get; set; } = "list";
        /// <summary>The server's feed reader for the «Lector» window (per computer: each one reaches the server by the name it can use).</summary>
        public string ReaderUrl { get; set; } = "";
        /// <summary>CruciGramix and rePub, the web apps of the NAS that open in a window like the reader's (per computer, as the reader).</summary>
        public string CrucigramixUrl { get; set; } = Scrinium.Core.Config.ReaderAddress.CrucigramixDefault;
        public string RepubUrl { get; set; } = Scrinium.Core.Config.ReaderAddress.RepubDefault;
        /// <summary>Where the web windows (Lector, CruciGramix, rePub) were and how big, by name, so they open the same way.</summary>
        public Dictionary<string, MacWindowPlace> WebWindows { get; set; } = new();
        /// <summary>The daily update of every index (Ajustes › Carpetas): on, its hour («03:00») and the day it last ran.</summary>
        public bool IndexDailyUpdate { get; set; }
        public string IndexDailyTime { get; set; } = Scrinium.Core.Config.DailySchedule.DefaultTime;
        public string IndexDailyLast { get; set; } = "";
        /// <summary>Thumbnails of PDF and ePub files in the icon view, kept beside the indexes (Ajustes › Carpetas).</summary>
        public bool Thumbnails { get; set; } = true;
        public string ListColumnWidths { get; set; } = "";
        public List<IndexDefinition> Bases { get; set; } = new();
        /// <summary>The index options of the Inbox (per Mac: whether its cloud files may be downloaded is this computer's decision). Null = the defaults; its name and folder are never taken from here.</summary>
        public IndexDefinition? InboxIndex { get; set; }
        public List<FeedSource> Feeds { get; set; } = new();

        /// <summary>The groups of the tree, in order, with their bases (those of this Mac too); the copy of the shared file's «BaseGroups».</summary>
        public List<BaseGroup> BaseGroups { get; set; } = new();

        /// <summary>The groups that are open in the tree (per Mac).</summary>
        public List<string> ExpandedGroups { get; set; } = new();
        public List<string> FavoriteFolders { get; set; } = new();
        public List<SavedSearch> SavedSearches { get; set; } = new();
        public List<string> RecentFolders { get; set; } = new();
        public List<PendingMove> PendingMoves { get; set; } = new();
        public string AiEndpoint { get; set; } = "http://localhost:1234";
        public string AiProvider { get; set; } = LlmClientFactory.LmStudio;
        public string AiModel { get; set; } = "";
        public Dictionary<string, string> AiProviderModels { get; set; } = new(StringComparer.OrdinalIgnoreCase)
        {
            [LlmClientFactory.LmStudio] = "",
            [LlmClientFactory.Gemini] = "gemini-3.5-flash-lite",
            [LlmClientFactory.Claude] = "claude-sonnet-5",
        };
        public List<string> AiLocalModels { get; set; } = new();
        public List<string> AiExtraModels { get; set; } = new();
        public Dictionary<string, string> AiTaskModels { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The DEVONthink branch of the tree and how to reach DEVONthink's MCP server (this Mac only).</summary>
        public MacDevonthinkSettings Devonthink { get; set; } = new();

        /// <summary>When a task's model fails, ask before sending the request to the default one (which may be a paid cloud model). Anaquel 2.1.0.</summary>
        public bool AskBeforeFallback { get; set; } = true;

        /// <summary>LM Studio's own API (/api/v1/chat) instead of the OpenAI-compatible one: it applies the reasoning setting and says when an answer was cut.</summary>
        public bool LmStudioNativeApi { get; set; } = true;

        /// <summary>Sampling and reasoning per LM Studio model (edited by hand in config.json). Null = <see cref="LmStudioProfile.Defaults"/>, so improvements to those reach every Mac.</summary>
        public List<LmStudioProfile>? LmStudioProfiles { get; set; }

        public LmStudioOptions LmStudioOptions(string task) => new()
        {
            NativeApi = LmStudioNativeApi,
            Profiles = LmStudioProfiles ?? LmStudioProfile.Defaults(),
            Task = task,
        };
        public double AiTemperature { get; set; } = 0.4;
        public string AiLanguage { get; set; } = "español";
        public string AiSummaryPrompt { get; set; } = FeedSummaryPrompt.Default;
        public string AiTranslationPrompt { get; set; } = FeedTranslationPrompt.Default;
        public bool FeedOldestFirst { get; set; } = true;
        public bool FeedAutoReadOnNext { get; set; }
        public bool CloseToTray { get; set; } = true;
        public string FeedCustomCss { get; set; } = "";
        public string FeedProfile { get; set; } = "A4";
        public string FeedPdfDirectory { get; set; } = "";
        public string FeedSummaryDirectory { get; set; } = "";
        public string CacheDirectory { get; set; } = "";
        public string IndexDirectory { get; set; } = "";
        public string InboxDirectory { get; set; } = "";
        public string WatchFolder { get; set; } = "";
        public string ArchiveFolder { get; set; } = "";
        public string ArchiveSubfolder { get; set; } = "scraps";
        public double WindowWidth { get; set; } = 1280;
        public double WindowHeight { get; set; } = 800;
        // Per-Mac Avalonia screen coordinates in device pixels; keep these local when importing another profile.
        public int? WindowX { get; set; }
        public int? WindowY { get; set; }
        public double TreePaneWidth { get; set; } = 250;
        public double ListPaneWidth { get; set; } = 490;
        public int WindowLayoutVersion { get; set; }
        public double ListPaneHeight { get; set; } = 320;
        public bool VerticalLayout { get; set; }
        public bool WindowMaximized { get; set; }
        public bool SuggestFolders { get; set; } = true;
        public ExtractionSettings Extraction { get; set; } = new();
        public bool OcrEnabled { get; set; }
        public bool OcrSpanish { get; set; } = true;
        public bool OcrEnglish { get; set; } = true;
        public bool OcrFrench { get; set; } = true;
        /// <summary>Active OCR languages (two-letter keys); null for settings from before the list, which use the three flags.</summary>
        public List<string>? OcrActive { get; set; }
        public int OcrMaxPages { get; set; }
        public int OcrRenderWidth { get; set; } = 2000;
        public int ScanThickness { get; set; } = 1;
        public int ScanBackground { get; set; } = 1;
        public bool ScanRemoveSpecks { get; set; } = true;
        public MacPdfAnnotationSettings PdfAnnotations { get; set; } = new();
        /// <summary>The bases «Anotaciones de los PDF» reads with «Las bases elegidas…» (local to this Mac).</summary>
        public List<string> NotesBases { get; set; } = new();
        /// <summary>Annotations first seen up to this moment (UTC ticks) are no longer «nuevas» (local to this Mac).</summary>
        public long NotesSeenUntil { get; set; }
        /// <summary>The «Documentos parecidos» strip under the preview is unfolded (local to this Mac).</summary>
        public bool ShowSimilar { get; set; }
        /// <summary>The style of the rendered Markdown previews; null = the built-in one, so its improvements arrive (local to this Mac).</summary>
        public string? MarkdownCss { get; set; }
        public MacThemeSettings Theme { get; set; } = new();
        public AudioSettings Audio { get; set; } = new();
        public string TranslatorAppPath { get; set; } = "";
        public List<AutoRule> AutoRules { get; set; } = new();
        public bool AlwaysOnTop { get; set; }
        public string ShortcutMove { get; set; } = "Meta+Shift+M";
        public string ShortcutCopy { get; set; } = "Meta+Shift+C";
        public string ShortcutGo { get; set; } = "Meta+Shift+G";
        public string ShortcutUndo { get; set; } = "Meta+Shift+Z";
        [JsonIgnore] public string? ImportedToggleWindowHotKey { get; set; }
        [JsonIgnore] public string? ImportedQuickCaptureHotKey { get; set; }
        [JsonIgnore] public string? ImportedScreenshotHotKey { get; set; }
        [JsonIgnore] public bool? ImportedStartAtLogin { get; set; }
    }

    private sealed record SelectionScope(IndexDefinition Definition, IReadOnlyList<string> Files, IReadOnlyList<string> Folders)
    {
        public int Count => Files.Count + Folders.Count;
    }

    private sealed class PendingMove
    {
        public string Source { get; set; } = "";
        public string Destination { get; set; } = "";
        public bool IsCopy { get; set; }
        public string? BatchId { get; set; }
    }

    private sealed record TransferHistoryItem(string Source, string Destination);
    private sealed record TransferHistoryEntry(string BatchId, bool IsCopy, IReadOnlyList<TransferHistoryItem> Items);

    private sealed class SavedSearch
    {
        public string Name { get; set; } = "";
        public string Query { get; set; } = "";
        public string? BaseRoot { get; set; }
        public string? FolderPath { get; set; }

        /// <summary>The group of bases it is limited to; null = none.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Group { get; set; }
    }
}

internal static class MacFolderEntryCountStatus
{
    public static string Format(string folderLabel, int count, bool readOnly)
    {
        var itemWord = count == 1 ? "elemento" : "elementos";
        var status = $"{folderLabel}: {count} {itemWord}.";
        return readOnly ? status + " Base de solo lectura." : status;
    }

    public static bool ShouldRefresh(string? status, string folderLabel)
    {
        if (string.IsNullOrEmpty(status) || !status.StartsWith(folderLabel + ": ", StringComparison.Ordinal)) return false;
        var suffixStart = status.IndexOf(' ', folderLabel.Length + 2);
        if (suffixStart < 0 || !int.TryParse(status.AsSpan(folderLabel.Length + 2, suffixStart - folderLabel.Length - 2), out var count))
            return false;
        var itemWord = count == 1 ? " elemento." : " elementos.";
        var suffix = status[suffixStart..];
        return string.Equals(suffix, itemWord, StringComparison.Ordinal) ||
               string.Equals(suffix, itemWord + " Base de solo lectura.", StringComparison.Ordinal);
    }
}
