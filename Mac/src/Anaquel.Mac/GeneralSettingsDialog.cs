using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using static Anaquel.Mac.MacDialogLayout;

namespace Anaquel.Mac;

internal sealed record GeneralSettingsResult(string TranslatorPath, string SharedFolder, Dictionary<string, string> Roots, bool ReplaceExistingSharedFile,
    string ToggleWindowHotKey, string QuickCaptureHotKey, string ScreenshotHotKey, string OpenFinderHotKey, bool StartAtLogin, bool SuggestFolders, bool FeedOldestFirst, bool FeedAutoReadOnNext,
    string FeedPdfDirectory, string CacheDirectory, string IndexDirectory, string WatchFolder, string InboxDirectory,
    string ShortcutMove, string ShortcutCopy, string ShortcutGo, string ShortcutUndo, bool CloseToTray,
    bool IndexDailyUpdate = false, string IndexDailyTime = Scrinium.Core.Config.DailySchedule.DefaultTime, bool Thumbnails = true);

internal enum InboxChangeAction { Cancel, KeepFiles, MoveFiles }

internal sealed class InboxChangeDialog : Window
{
    public InboxChangeDialog(int count)
    {
        Title = "Cambiar carpeta Inbox";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = $"El Inbox actual contiene {count} elemento(s). ¿Qué quieres hacer al cambiar la carpeta?",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Mover traslada los elementos sin sobrescribir archivos. Dejar en origen conserva los originales en su ubicación actual.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var keep = new Button { Content = "Dejar en origen" };
        var move = new Button { Content = "Mover elementos", IsDefault = true };
        cancel.Click += (_, _) => Close(InboxChangeAction.Cancel);
        keep.Click += (_, _) => Close(InboxChangeAction.KeepFiles);
        move.Click += (_, _) => Close(InboxChangeAction.MoveFiles);
        actions.Children.Add(cancel); actions.Children.Add(keep); actions.Children.Add(move);
        panel.Children.Add(actions);
        Content = panel;
    }
}

internal sealed class IndexStorageMoveConfirmationDialog : Window
{
    public IndexStorageMoveConfirmationDialog(int count, long bytes)
    {
        Title = "Cambiar carpeta de índices";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Se moverán {count} índice(s) ({IndexStorageService.FormatSize(bytes)}) a la carpeta elegida. No hace falta reindexar; las bases documentales no se modificarán.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Los índices se copian primero y solo se retiran de su ubicación anterior cuando la copia está completa.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var move = new Button { Content = "Mover índices", IsDefault = true };
        cancel.Click += (_, _) => Close(false);
        move.Click += (_, _) => Close(true);
        actions.Children.Add(cancel);
        actions.Children.Add(move);
        panel.Children.Add(actions);
        Content = panel;
    }
}

internal sealed class GeneralSettingsDialog : Window
{
    private readonly TextBox _translatorPath = new();
    private readonly TextBox _sharedFolder = new();
    private readonly TextBox _roots = new() { MinHeight = 110, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontFamily = "Menlo, monospace" };
    private readonly CheckBox _replaceExisting = new() { Content = "Reemplazar el archivo compartido que ya exista" };
    private readonly TextBlock _sharedStatus = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBox _toggleHotKey = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Pulsa una combinación" };
    private readonly TextBox _captureHotKey = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Pulsa una combinación" };
    private readonly TextBox _screenshotHotKey = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Pulsa una combinación" };
    private readonly TextBox _finderHotKey = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Sin atajo" };
    private readonly TextBox _shortcutMove = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Pulsa una combinación" };
    private readonly TextBox _shortcutCopy = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Pulsa una combinación" };
    private readonly TextBox _shortcutGo = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Pulsa una combinación" };
    private readonly TextBox _shortcutUndo = new() { Width = 190, IsReadOnly = true, PlaceholderText = "Pulsa una combinación" };
    private readonly CheckBox _startAtLogin = new() { Content = "Abrir Scrinium automáticamente al iniciar sesión" };
    private readonly CheckBox _closeToTray = new() { Content = "Mantener Scrinium activo al cerrar la ventana" };
    private readonly CheckBox _indexDaily = new() { Content = "Actualizar todos los índices cada día a las" };
    private readonly TextBox _indexDailyTime = new() { Width = 70, PlaceholderText = "03:00" };
    private readonly CheckBox _thumbnails = new() { Content = "Miniaturas de PDF y ePub en la vista de iconos" };
    private readonly CheckBox _feedOldestFirst = new() { Content = "Feeds: mostrar primero las entradas más antiguas" };
    private readonly CheckBox _suggestFolders = new() { Content = "Recomendar destinos similares al mover o copiar documentos" };
    private readonly CheckBox _feedAutoReadOnNext = new() { Content = "Feeds: marcar como leída la entrada al avanzar con J o Espacio" };
    private readonly TextBox _feedPdfDirectory = new() { MinWidth = 0, PlaceholderText = "Vacío: Inbox local" };
    private readonly TextBox _cacheDirectory = new() { MinWidth = 0, IsReadOnly = true, PlaceholderText = "Desactivada" };
    private readonly TextBox _watchFolder = new() { MinWidth = 0, IsReadOnly = true, PlaceholderText = "Desactivada" };
    private readonly TextBlock _watchStatus = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 };
    private readonly TextBox _indexDirectoryBox = new() { MinWidth = 0, IsReadOnly = true };
    private readonly TextBox _inboxDirectoryBox = new() { MinWidth = 0, IsReadOnly = true };
    private readonly TextBlock _inboxStatus = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 };
    private readonly TextBlock _indexDirectoryInfo = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 };
    private readonly string _currentIndexDirectory;
    private readonly string _defaultIndexDirectory;
    private readonly string _defaultInboxDirectory;
    private readonly string _dataDirectory;
    private readonly string _inboxDirectory;
    private readonly IReadOnlyList<string> _baseRoots;
    private string _indexDirectorySetting;
    private string _inboxDirectorySetting;
    private readonly bool _initialStartAtLogin;

    public GeneralSettingsDialog(string translatorPath, MacMachineSettings machine, bool suggestFolders, bool feedOldestFirst, bool feedAutoReadOnNext,
        string feedPdfDirectory, string cacheDirectory, string indexDirectorySetting, string watchFolder, string inboxDirectorySetting,
        string dataDirectory, string inboxDirectory, IEnumerable<string> baseRoots,
        string shortcutMove = "Meta+Shift+M", string shortcutCopy = "Meta+Shift+C", string shortcutGo = "Meta+Shift+G", string shortcutUndo = "Meta+Shift+Z",
        bool closeToTray = true, bool indexDailyUpdate = false, string indexDailyTime = Scrinium.Core.Config.DailySchedule.DefaultTime, bool thumbnails = true)
    {
        Title = "Ajustes de Scrinium";
        Width = 700;
        Height = 640;
        MinWidth = 560;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _translatorPath.Text = translatorPath;
        _sharedFolder.Text = machine.SharedFolder;
        _roots.Text = string.Join(Environment.NewLine, machine.Roots.Where(pair => !string.Equals(pair.Key, "Inbox", StringComparison.OrdinalIgnoreCase)).OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} = {pair.Value}"));
        _toggleHotKey.Text = machine.ToggleWindowHotKey;
        _captureHotKey.Text = machine.QuickCaptureHotKey;
        _screenshotHotKey.Text = machine.ScreenshotHotKey;
        _finderHotKey.Text = machine.OpenFinderHotKey;
        HookGlobalHotKeyCapture(_finderHotKey);
        HookGlobalHotKeyCapture(_toggleHotKey);
        HookGlobalHotKeyCapture(_captureHotKey);
        HookGlobalHotKeyCapture(_screenshotHotKey);
        _shortcutMove.Text = shortcutMove; _shortcutCopy.Text = shortcutCopy; _shortcutGo.Text = shortcutGo; _shortcutUndo.Text = shortcutUndo;
        HookShortcutCapture(_shortcutMove); HookShortcutCapture(_shortcutCopy); HookShortcutCapture(_shortcutGo); HookShortcutCapture(_shortcutUndo);
        _startAtLogin.IsChecked = machine.StartAtLogin;
        _closeToTray.IsChecked = closeToTray;
        _indexDaily.IsChecked = indexDailyUpdate;
        _indexDailyTime.Text = indexDailyTime;
        _thumbnails.IsChecked = thumbnails;
        _initialStartAtLogin = machine.StartAtLogin;
        _suggestFolders.IsChecked = suggestFolders;
        _feedOldestFirst.IsChecked = feedOldestFirst;
        _feedAutoReadOnNext.IsChecked = feedAutoReadOnNext;
        _feedPdfDirectory.Text = feedPdfDirectory;
        _cacheDirectory.Text = cacheDirectory;
        _watchFolder.Text = watchFolder;
        _indexDirectorySetting = indexDirectorySetting;
        _inboxDirectorySetting = inboxDirectorySetting;
        _currentIndexDirectory = string.IsNullOrWhiteSpace(indexDirectorySetting) ? Path.Combine(dataDirectory, "Indexes") : Path.GetFullPath(indexDirectorySetting);
        _defaultIndexDirectory = Path.Combine(dataDirectory, "Indexes");
        _defaultInboxDirectory = Path.Combine(dataDirectory, "Inbox");
        _dataDirectory = dataDirectory;
        _inboxDirectory = inboxDirectory;
        _baseRoots = baseRoots.ToArray();
        // Tabs, as the settings of Anaquel for Windows; the messages and the buttons stay below them
        var folders = Page();
        var sync = Page();
        var shortcutsPage = Page();
        var general = Page();
        var panel = general;
        panel.Children.Add(Heading("Traductor ePub", top: false));
        panel.Children.Add(new TextBlock { Text = "Aplicación .app instalada", Opacity = 0.8 });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(_translatorPath);
        var choose = new Button { Content = "Elegir…" };
        choose.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = "Selecciona EpubTranslator.app" });
            _translatorPath.Text = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault() ?? _translatorPath.Text;
        };
        row.Children.Add(choose);
        panel.Children.Add(Fill(row));
        panel = folders;
        panel.Children.Add(Heading("Carpeta del Inbox", top: false));
        panel.Children.Add(new TextBlock
        {
            Text = "Al cambiar la ubicación puedes mover los elementos actuales o dejarlos en la carpeta anterior.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        var inboxRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        inboxRow.Children.Add(_inboxDirectoryBox);
        var chooseInbox = new Button { Content = "Elegir…" };
        chooseInbox.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = "Carpeta del Inbox" });
            if (selected.Count == 0) return;
            var path = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(path)) return;
            var error = InboxStorageService.Validate(path, _inboxDirectory, _dataDirectory, _currentIndexDirectory, _baseRoots,
                _watchFolder.Text, _sharedFolder.Text);
            _inboxStatus.Text = error ?? "La carpeta se usará solo en este Mac.";
            if (error is null) SetInboxDirectory(path);
        };
        var defaultInbox = new Button { Content = "Por defecto" };
        defaultInbox.Click += (_, _) => SetInboxDirectory("");
        inboxRow.Children.Add(chooseInbox); inboxRow.Children.Add(defaultInbox);
        panel.Children.Add(Fill(inboxRow));
        panel.Children.Add(_inboxStatus);
        SetInboxDirectory(_inboxDirectorySetting);
        panel.Children.Add(Heading("Carpeta local de índices de búsqueda"));
        panel.Children.Add(new TextBlock
        {
            Text = "Puedes mover los índices existentes a otro disco sin volver a indexar. No se recomienda una carpeta sincronizada por nube.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        var indexRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        indexRow.Children.Add(_indexDirectoryBox);
        var chooseIndexes = new Button { Content = "Elegir…" };
        chooseIndexes.Click += async (_, _) => await ChooseIndexDirectoryAsync();
        var defaultIndexes = new Button { Content = "Por defecto" };
        defaultIndexes.Click += (_, _) => { _indexDirectorySetting = ""; _ = RefreshIndexDirectoryInfoAsync(); };
        indexRow.Children.Add(chooseIndexes);
        indexRow.Children.Add(defaultIndexes);
        panel.Children.Add(Fill(indexRow));
        panel.Children.Add(_indexDirectoryInfo);
        _ = RefreshIndexDirectoryInfoAsync();
        var dailyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Avalonia.Thickness(0, 10, 0, 0) };
        _indexDaily.VerticalAlignment = VerticalAlignment.Center;
        dailyRow.Children.Add(_indexDaily);
        dailyRow.Children.Add(_indexDailyTime);
        panel.Children.Add(dailyRow);
        _thumbnails.Margin = new Avalonia.Thickness(0, 10, 0, 0);
        panel.Children.Add(_thumbnails);
        panel.Children.Add(new TextBlock
        {
            Text = "La primera página del PDF o la portada del ePub. Se guardan junto a los índices (unos 17 KB por PDF y 12 KB por ePub) y se ponen al día con cada actualización del índice; las que falten se hacen al verlas. Nunca se baja un fichero que esté solo en la nube.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Lo mismo que «Actualizar todos los índices», con Scrinium abierto. Si a esa hora el Mac estaba apagado o dormido, se hace en cuanto se pueda ese mismo día. Solo los índices que ya existen.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        panel = sync;
        panel.Children.Add(Heading("Carpeta sincronizada", top: false));
        panel.Children.Add(new TextBlock { Text = "Para compartir bases, favoritos, búsquedas guardadas y feeds entre equipos.", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 });
        var sharedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sharedRow.Children.Add(_sharedFolder);
        var chooseShared = new Button { Content = "Elegir…" };
        chooseShared.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = "Elige una carpeta local sincronizada" });
            _sharedFolder.Text = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault() ?? _sharedFolder.Text;
        };
        sharedRow.Children.Add(chooseShared);
        panel.Children.Add(Fill(sharedRow));
        panel.Children.Add(_replaceExisting);
        panel.Children.Add(Heading("Alias de carpetas"));
        panel.Children.Add(new TextBlock { Text = "Uno por línea. Ejemplo: Libros = /Users/tuusuario/Library/Mobile Documents/Libros", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 });
        panel.Children.Add(_roots);
        panel.Children.Add(new TextBlock
        {
            Text = "Para compartir una ruta entre Macs, añade un alias que apunte a esa carpeta. Las rutas sin alias se guardan como rutas absolutas en scrinium-shared.json.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        panel.Children.Add(new TextBlock { Text = "También puedes añadir bases desde iCloud Drive, Dropbox o Google Drive; Scrinium trabaja con sus carpetas locales sincronizadas.", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 });
        panel = general;
        panel.Children.Add(Heading("Transferencias"));
        panel.Children.Add(_suggestFolders);
        panel = folders;
        panel.Children.Add(Heading("Carpeta vigilada"));
        panel.Children.Add(new TextBlock { Text = "Mover al Inbox los archivos que terminan de llegar a esta carpeta (solo en este Mac).", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 });
        var watchRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        watchRow.Children.Add(_watchFolder);
        var chooseWatch = new Button { Content = "Elegir…" };
        chooseWatch.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = "Carpeta que se moverá al Inbox" });
            if (selected.Count == 0) return;
            var path = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(path)) return;
            var error = MacInboxFolderWatcher.Validate(path, _inboxDirectory, _dataDirectory, _currentIndexDirectory, _baseRoots);
            _watchStatus.Text = error ?? "La carpeta vigilada espera a que cada archivo termine de escribirse antes de moverlo.";
            if (error is null) _watchFolder.Text = Path.GetFullPath(path);
        };
        var disableWatch = new Button { Content = "Desactivar" };
        disableWatch.Click += (_, _) => _watchFolder.Text = "";
        watchRow.Children.Add(chooseWatch); watchRow.Children.Add(disableWatch);
        panel.Children.Add(Fill(watchRow));
        panel.Children.Add(_watchStatus);
        panel = general;
        panel.Children.Add(Heading("Lectura de feeds"));
        panel.Children.Add(_feedOldestFirst);
        panel.Children.Add(_feedAutoReadOnNext);
        panel.Children.Add(new TextBlock { Text = "Carpeta de salida de PDF de feeds (vacía = Inbox local)" });
        var pdfFolderRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pdfFolderRow.Children.Add(_feedPdfDirectory);
        var choosePdfFolder = new Button { Content = "Elegir…" };
        choosePdfFolder.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Selecciona la carpeta de salida de los PDF de feeds",
            });
            _feedPdfDirectory.Text = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault() ?? _feedPdfDirectory.Text;
        };
        var useInbox = new Button { Content = "Inbox" };
        useInbox.Click += (_, _) => _feedPdfDirectory.Text = "";
        pdfFolderRow.Children.Add(choosePdfFolder);
        pdfFolderRow.Children.Add(useInbox);
        panel.Children.Add(Fill(pdfFolderRow));
        panel = folders;
        panel.Children.Add(Heading("Copia secundaria"));
        panel.Children.Add(new TextBlock { Text = "Copia de los archivos generados; si está dentro de una base, se indexa con ella.", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 });
        var cacheRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        cacheRow.Children.Add(_cacheDirectory);
        var chooseCache = new Button { Content = "Elegir…" };
        chooseCache.Click += async (_, _) =>
        {
            var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Selecciona una carpeta para copias secundarias",
            });
            _cacheDirectory.Text = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault() ?? _cacheDirectory.Text;
        };
        var disableCache = new Button { Content = "Desactivar" };
        disableCache.Click += (_, _) => _cacheDirectory.Text = "";
        cacheRow.Children.Add(chooseCache);
        cacheRow.Children.Add(disableCache);
        panel.Children.Add(Fill(cacheRow));
        panel = shortcutsPage;
        panel.Children.Add(Heading("Atajos globales", top: false));
        panel.Children.Add(new TextBlock { Text = "Control+Option+tecla, desde cualquier app. Capturar selección envía ⌘C a la app activa.", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 });
        AddHotKeyRow(panel, "Mostrar u ocultar Scrinium", _toggleHotKey);
        AddHotKeyRow(panel, "Capturar selección", _captureHotKey);
        AddHotKeyRow(panel, "Capturar región de pantalla", _screenshotHotKey);
        AddHotKeyRow(panel, "Abrir una ventana del Finder", _finderHotKey);
        var noFinderHotKey = new Button { Content = "Sin atajo para el Finder", HorizontalAlignment = HorizontalAlignment.Left };
        noFinderHotKey.Click += (_, _) => { _finderHotKey.Text = ""; _sharedStatus.Text = "El Finder quedará sin atajo. Pulsa Guardar para aplicarlo."; };
        panel.Children.Add(noFinderHotKey);
        panel.Children.Add(Note("⌘E es «Expulsar» en el Finder y «Usar la selección para buscar» en muchas apps: mientras Scrinium esté abierto, el atajo del Finder les gana. Si echas de menos ese uso, elige otra combinación o déjalo sin atajo."));
        panel.Children.Add(Heading("Permisos de macOS"));
        panel.Children.Add(new TextBlock
        {
            Text = "macOS puede pedir Automatización para controlar System Events y permiso de Accesibilidad para Capturar selección. El permiso de Finder es independiente y solo habilita acciones como Mostrar en Finder.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        var privacyActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var privacyStatus = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 };
        AddPrivacyButton(privacyActions, "Automatización…", MacPrivacySettingsPane.Automation,
            "Se abrió Automatización en Ajustes del Sistema.", privacyStatus);
        AddPrivacyButton(privacyActions, "Accesibilidad…", MacPrivacySettingsPane.Accessibility,
            "Se abrió el panel de privacidad relacionado con Accesibilidad y control de apps.", privacyStatus);
        AddPrivacyButton(privacyActions, "Grabación de pantalla…", MacPrivacySettingsPane.ScreenRecording,
            "Se abrió Grabación de pantalla en Ajustes del Sistema.", privacyStatus);
        panel.Children.Add(privacyActions);
        panel.Children.Add(new TextBlock
        {
            Text = "Según la versión de macOS, el permiso de Accesibilidad puede aparecer agrupado como «Control de dispositivos y acceso a datos».",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.8,
        });
        panel.Children.Add(privacyStatus);
        var resetShortcuts = new Button { Content = "Restaurar atajos por defecto", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        resetShortcuts.Click += (_, _) =>
        {
            _toggleHotKey.Text = "Control+Option+Shift+W";
            _captureHotKey.Text = "Control+Option+Shift+N";
            _screenshotHotKey.Text = "Control+Option+Shift+P";
            _finderHotKey.Text = MacMachineSettings.DefaultOpenFinderHotKey;
            _shortcutMove.Text = "Meta+Shift+M";
            _shortcutCopy.Text = "Meta+Shift+C";
            _shortcutGo.Text = "Meta+Shift+G";
            _shortcutUndo.Text = "Meta+Shift+Z";
            _sharedStatus.Text = "Se restauraron los atajos predeterminados. Pulsa Guardar para aplicarlos.";
        };
        panel.Children.Add(resetShortcuts);
        panel.Children.Add(Heading("Atajos de Scrinium (⌘+Mayús+tecla)"));
        panel.Children.Add(new TextBlock { Text = "Selecciona cada campo y pulsa la combinación deseada (incluye ⌘ y Mayús). ⌘Q sigue reservado para salir según macOS.", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8 });
        AddHotKeyRow(panel, "Mover selección", _shortcutMove);
        AddHotKeyRow(panel, "Copiar selección", _shortcutCopy);
        AddHotKeyRow(panel, "Ir a una carpeta", _shortcutGo);
        AddHotKeyRow(panel, "Deshacer movimiento", _shortcutUndo);
        panel = general;
        panel.Children.Add(Heading("Ventana e inicio de sesión"));
        panel.Children.Add(_closeToTray);
        var canConfigureLaunchAgent = MacLaunchAtLoginService.CanConfigure(OperatingSystem.IsMacOS(),
            Environment.GetEnvironmentVariable("SCRINIUM_MAC_DATA_DIR"), AppContext.BaseDirectory, Environment.ProcessPath);
        _startAtLogin.IsVisible = canConfigureLaunchAgent;
        if (canConfigureLaunchAgent)
        {
            panel.Children.Add(_startAtLogin);
            panel.Children.Add(new TextBlock { Text = "Al activarlo se añadirá una LaunchAgent de usuario. Puedes desactivarlo aquí para quitarla.", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        }
        _sharedFolder.TextChanged += (_, _) => UpdateSharedStatus();
        _replaceExisting.IsVisible = File.Exists(SharedProfileService.SharedFile(machine.SharedFolder));
        _sharedStatus.Text = _replaceExisting.IsVisible
            ? "Ya existe scrinium-shared.json. Por defecto se cargará; marca la casilla para reemplazarlo con la configuración de este Mac."
            : "Si la carpeta está vacía, Scrinium creará el archivo compartido al guardar.";
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancelar" };
        var save = new Button { Content = "Guardar" };
        cancel.Click += (_, _) => Close(null);
        save.Click += (_, _) => Save();
        MarkButtons(cancel, save);
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        // resetShortcuts was added after the global shortcuts; the shortcuts of Anaquel follow it, so it goes to the end of its tab
        shortcutsPage.Children.Remove(resetShortcuts);
        resetShortcuts.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        shortcutsPage.Children.Add(resetShortcuts);
        Tabbed(this, new[] { ("Carpetas", folders), ("Sincronización", sync), ("Atajos", shortcutsPage), ("General", general) }, actions, _sharedStatus);
    }

    private void UpdateSharedStatus()
    {
        var fileExists = !string.IsNullOrWhiteSpace(_sharedFolder.Text) && File.Exists(SharedProfileService.SharedFile(_sharedFolder.Text.Trim()));
        _replaceExisting.IsVisible = fileExists;
        _sharedStatus.Text = fileExists
            ? "Ya existe scrinium-shared.json. Por defecto se cargará; marca la casilla para reemplazarlo con la configuración de este Mac."
            : "Si la carpeta está vacía, Scrinium creará el archivo compartido al guardar.";
    }

    private void Save()
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (_roots.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('=');
            if (separator < 1) { _sharedStatus.Text = $"Línea de alias no válida: «{line}». Usa Alias = ruta absoluta."; return; }
            var alias = line[..separator].Trim();
            var path = line[(separator + 1)..].Trim();
            if (!roots.TryAdd(alias, path)) { _sharedStatus.Text = $"El alias «{alias}» está repetido."; return; }
        }
        var error = SharedProfileService.ValidateRoots(roots);
        if (error is not null) { _sharedStatus.Text = error; return; }
        var translatorPath = _translatorPath.Text?.Trim() ?? "";
        if (translatorPath.Length > 0 && !MacAppBundleService.IsAppBundle(translatorPath))
        { _sharedStatus.Text = "Selecciona EpubTranslator.app (debe contener Contents/Info.plist) o deja la ruta vacía."; return; }
        var finderChord = _finderHotKey.Text?.Trim() ?? "";
        var chords = new[] { _toggleHotKey.Text?.Trim() ?? "", _captureHotKey.Text?.Trim() ?? "", _screenshotHotKey.Text?.Trim() ?? "" }
            .Concat(finderChord.Length > 0 ? new[] { finderChord } : Array.Empty<string>()).ToArray();
        foreach (var chord in chords)
            if (!MacGlobalHotKeyService.TryParseChord(chord, out _, out error)) { _sharedStatus.Text = error; return; }
        if (chords.Select(chord => MacGlobalHotKeyService.TryParseChord(chord, out var parsed, out _) ? parsed.Identity : "")
            .Distinct(StringComparer.Ordinal).Count() != chords.Length)
        { _sharedStatus.Text = "Cada acción debe tener un atajo distinto."; return; }
        var appShortcuts = new[] { _shortcutMove.Text?.Trim() ?? "", _shortcutCopy.Text?.Trim() ?? "", _shortcutGo.Text?.Trim() ?? "", _shortcutUndo.Text?.Trim() ?? "" };
        Avalonia.Input.KeyGesture[] parsedShortcuts;
        try { parsedShortcuts = appShortcuts.Select(Avalonia.Input.KeyGesture.Parse).ToArray(); }
        catch { _sharedStatus.Text = "Atajo no válido. Usa el formato Meta+Shift+M."; return; }
        if (parsedShortcuts.Any(g => !g.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta) || !g.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift)))
        { _sharedStatus.Text = "Los atajos de Scrinium deben incluir Meta y Mayús."; return; }
        if (parsedShortcuts.Any(g => (g.Key == Avalonia.Input.Key.F && g.KeyModifiers == (Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Shift)) ||
            (g.Key == Avalonia.Input.Key.N && g.KeyModifiers == (Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Shift)) ||
            (g.Key == Avalonia.Input.Key.A && g.KeyModifiers == (Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Shift)) ||
            (g.Key == Avalonia.Input.Key.I && g.KeyModifiers == (Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Shift))))
        { _sharedStatus.Text = "Ese atajo ya está reservado por Scrinium para buscar por nombre, crear notas, abrir audio o ir al Inbox."; return; }
        if (parsedShortcuts.Select(g => $"{g.Key}:{g.KeyModifiers}").Distinct(StringComparer.Ordinal).Count() != parsedShortcuts.Length)
        { _sharedStatus.Text = "Cada acción de Scrinium debe tener un atajo distinto."; return; }
        if (chords.Any(global => parsedShortcuts.Any(local => MacGlobalHotKeyCapturePolicy.ConflictsWithGlobal(global, local))))
        { _sharedStatus.Text = "Un atajo global coincide con uno de Scrinium; el atajo de la lista no funcionaría."; return; }
        var folder = _sharedFolder.Text?.Trim() ?? "";
        var inboxError = InboxStorageService.Validate(
            string.IsNullOrWhiteSpace(_inboxDirectorySetting) ? _defaultInboxDirectory : _inboxDirectorySetting,
            _inboxDirectory, _dataDirectory, _currentIndexDirectory, _baseRoots, _watchFolder.Text, folder);
        if (inboxError is not null) { _sharedStatus.Text = "Carpeta Inbox no válida: " + inboxError; return; }
        var watchFolder = _watchFolder.Text?.Trim() ?? "";
        var watchError = MacInboxFolderWatcher.Validate(watchFolder, _inboxDirectory, _dataDirectory, _currentIndexDirectory, _baseRoots);
        if (watchError is not null) { _sharedStatus.Text = "Carpeta vigilada no válida: " + watchError; return; }
        if (folder.Length > 0 && !Path.IsPathRooted(folder)) { _sharedStatus.Text = "La carpeta compartida debe ser una ruta absoluta."; return; }
        var replaceExisting = folder.Length > 0 && File.Exists(SharedProfileService.SharedFile(folder)) && _replaceExisting.IsChecked == true;
        if (!Scrinium.Core.Config.DailySchedule.TryParseTime(_indexDailyTime.Text, out var dailyAt))
        { _sharedStatus.Text = "La hora de la actualización diaria de los índices no es válida: escríbela como 03:00."; return; }
        Close(new GeneralSettingsResult(translatorPath, folder, roots, replaceExisting,
            _toggleHotKey.Text?.Trim() ?? "", _captureHotKey.Text?.Trim() ?? "", _screenshotHotKey.Text?.Trim() ?? "", finderChord,
            _startAtLogin.IsVisible ? _startAtLogin.IsChecked == true : _initialStartAtLogin,
            _suggestFolders.IsChecked == true, _feedOldestFirst.IsChecked == true, _feedAutoReadOnNext.IsChecked == true,
            _feedPdfDirectory.Text?.Trim() ?? "", _cacheDirectory.Text?.Trim() ?? "", _indexDirectorySetting, watchFolder, _inboxDirectorySetting,
            appShortcuts[0], appShortcuts[1], appShortcuts[2], appShortcuts[3], _closeToTray.IsChecked == true,
            _indexDaily.IsChecked == true, Scrinium.Core.Config.DailySchedule.Format(dailyAt), _thumbnails.IsChecked == true));
    }

    private void SetInboxDirectory(string? setting)
    {
        var full = string.IsNullOrWhiteSpace(setting) ? _defaultInboxDirectory : Path.GetFullPath(setting);
        _inboxDirectorySetting = PathSemantics.PathsEqual(full, _defaultInboxDirectory)
            ? ""
            : full;
        _inboxDirectoryBox.Text = full + (string.IsNullOrWhiteSpace(_inboxDirectorySetting) ? "  (por defecto)" : "");
    }

    private async Task ChooseIndexDirectoryAsync()
    {
        var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Carpeta local para los índices de búsqueda",
        });
        if (selected.Count == 0) return;
        var path = MacStorageItemPaths.GetLocalPathsAndDispose(selected).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(path)) return;
        var error = IndexStorageService.Validate(path, _currentIndexDirectory, _dataDirectory, _inboxDirectory, _baseRoots,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (error is not null)
        {
            _indexDirectoryInfo.Text = error;
            return;
        }
        _indexDirectorySetting = PathSemantics.PathsEqual(Path.GetFullPath(path), _defaultIndexDirectory)
            ? ""
            : Path.GetFullPath(path);
        await RefreshIndexDirectoryInfoAsync();
    }

    private async Task RefreshIndexDirectoryInfoAsync()
    {
        var effective = string.IsNullOrWhiteSpace(_indexDirectorySetting) ? _defaultIndexDirectory : Path.GetFullPath(_indexDirectorySetting);
        _indexDirectoryBox.Text = effective + (string.IsNullOrWhiteSpace(_indexDirectorySetting) ? "  (por defecto)" : "");
        _indexDirectoryInfo.Text = "Calculando el espacio ocupado y disponible…";
        var (count, bytes) = await Task.Run(() =>
        {
            var folders = IndexStorageService.IndexFolders(_currentIndexDirectory);
            return (folders.Count, IndexStorageService.SizeOf(folders));
        });
        var free = IndexStorageService.FreeSpace(effective);
        _indexDirectoryInfo.Text = $"{count} índice(s), {IndexStorageService.FormatSize(bytes)}" +
            (free.HasValue ? $" · espacio libre en destino: {IndexStorageService.FormatSize(free.Value)}" : "");
    }

    private static void AddHotKeyRow(StackPanel panel, string label, TextBox input)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new TextBlock { Text = label, Width = 225, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(input);
        panel.Children.Add(row);
    }

    private static void AddPrivacyButton(StackPanel panel, string title, MacPrivacySettingsPane pane, string statusMessage, TextBlock status)
    {
        var button = new Button { Content = title, IsEnabled = OperatingSystem.IsMacOS() };
        button.Click += (_, _) =>
        {
            try
            {
                MacPrivacySettingsService.Open(pane);
                status.Text = statusMessage;
            }
            catch (Exception ex)
            {
                status.Text = $"No se pudo abrir el panel de permisos: {ex.Message}";
            }
        };
        panel.Children.Add(button);
    }

    private void HookGlobalHotKeyCapture(TextBox input)
    {
        input.KeyDown += (_, e) =>
        {
            if (MacGlobalHotKeyCapturePolicy.IsModifierKey(e.Key))
            {
                e.Handled = true;
                return;
            }
            if (MacGlobalHotKeyCapturePolicy.TryFormat(e.Key, e.KeyModifiers, out var chord, out var error))
            {
                input.Text = chord;
                _sharedStatus.Text = "Atajo global capturado. Pulsa Guardar para aplicarlo.";
            }
            else if (!string.IsNullOrEmpty(error)) _sharedStatus.Text = error;
            e.Handled = true;
        };
    }

    private void HookShortcutCapture(TextBox input)
    {
        input.KeyDown += (_, e) =>
        {
            if (e.Key is Avalonia.Input.Key.LeftShift or Avalonia.Input.Key.RightShift or
                Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl or
                Avalonia.Input.Key.LeftAlt or Avalonia.Input.Key.RightAlt or
                Avalonia.Input.Key.LWin or Avalonia.Input.Key.RWin)
            {
                e.Handled = true;
                return;
            }
            var modifiers = new List<string>();
            if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)) modifiers.Add("Meta");
            if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) modifiers.Add("Control");
            if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt)) modifiers.Add("Alt");
            if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift)) modifiers.Add("Shift");
            if (!modifiers.Contains("Meta") || !modifiers.Contains("Shift") || e.Key == Avalonia.Input.Key.None)
            {
                _sharedStatus.Text = "Para asignar un atajo, pulsa una tecla junto con ⌘ y Mayús.";
                e.Handled = true;
                return;
            }
            input.Text = string.Join("+", modifiers.Append(e.Key.ToString()));
            _sharedStatus.Text = "Atajo capturado. Pulsa Guardar para aplicarlo.";
            e.Handled = true;
        };
    }
}
