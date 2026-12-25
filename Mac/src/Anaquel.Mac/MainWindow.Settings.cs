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
    private async Task ConfigureExtractionSettingsAsync()
    {
        var dialog = new ExtractionSettingsDialog(_config.Extraction, _machineSettings.LaminaPdfText);
        var settings = await dialog.ShowDialog<ExtractionSettings?>(this);
        if (settings is null) return;
        var extensionsChanged = !string.Equals(_config.Extraction.ExtraTextExtensions, settings.ExtraTextExtensions, StringComparison.OrdinalIgnoreCase);
        _config.Extraction = settings;
        ApplyExtractionSettings(settings);
        SaveConfig();
        if (dialog.LaminaPdfText != _machineSettings.LaminaPdfText)
        {
            LaminaText.Enabled = _machineSettings.LaminaPdfText = dialog.LaminaPdfText;
            try { SharedProfileService.SaveMachine(_dataDirectory, _machineSettings); }
            catch (Exception ex) { _status.Text = "No se pudo guardar el ajuste de los PDF: " + ex.Message; return; }
        }
        _status.Text = extensionsChanged
            ? "Límites guardados. Los límites numéricos se aplican ahora; las extensiones nuevas se registran al reiniciar Anaquel."
            : "Límites de extracción guardados y aplicados.";
    }

    private async Task ConfigureThemeAsync()
    {
        var previous = MacThemeSettingsService.Normalize(_config.Theme).Copy();
        var selected = await new MacThemeSettingsDialog(previous).ShowDialog<MacThemeSettings?>(this);
        if (selected is null)
        {
            MacThemeSettingsService.Apply(previous);
            return;
        }

        _config.Theme = MacThemeSettingsService.Normalize(selected);
        try
        {
            SaveConfig();
            MacThemeSettingsService.Apply(_config.Theme);
            _status.Text = "Preferencias de apariencia guardadas.";
        }
        catch (Exception ex)
        {
            _config.Theme = previous;
            MacThemeSettingsService.Apply(previous);
            _status.Text = "No se pudieron guardar las preferencias de apariencia: " + ex.Message;
        }
    }

    private static void ApplyExtractionSettings(ExtractionSettings settings)
    {
        ExtractionLimits.TextMb = settings.TextMb;
        ExtractionLimits.XmlPartMb = settings.XmlPartMb;
        ExtractionLimits.EpubChapterMb = settings.EpubChapterMb;
        ExtractionLimits.ZipEntryMb = settings.ZipEntryMb;
        ExtractionLimits.ZipTotalMb = settings.ZipTotalMb;
        ExtractionLimits.ZipCharsM = settings.ZipCharsM;
        ExtractionLimits.HighlightCharsM = settings.HighlightCharsM;
        ExtractionLimits.PreviewCharsM = settings.PreviewCharsM;
        ExtractionLimits.ExtraTextExtensions = settings.ExtraTextExtensions
            .Split(new[] { ' ', ',', ';', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.StartsWith('.') ? value : "." + value)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Ajustes; when the save stops before the end, the reason (shown in the status bar) also goes to the log.</summary>
    private async Task ConfigureGeneralSettingsAsync()
    {
        var before = _status.Text;
        var saved = false;
        try { saved = await ConfigureGeneralSettingsCoreAsync(); }
        finally
        {
            if (saved) MacAppLog.Info("Ajustes guardados.");
            else if (!string.Equals(_status.Text, before, StringComparison.Ordinal)) MacAppLog.Warn("Ajustes no guardados: " + _status.Text);
        }
    }

    private async Task<bool> ConfigureGeneralSettingsCoreAsync()
    {
        var result = await new GeneralSettingsDialog(_config.TranslatorAppPath, _machineSettings,
            _config.SuggestFolders, _config.FeedOldestFirst, _config.FeedAutoReadOnNext, _config.FeedPdfDirectory, _config.CacheDirectory,
            _config.IndexDirectory, _config.WatchFolder, _config.InboxDirectory, _dataDirectory, _inboxDirectory,
            _config.Bases.Select(definition => definition.BaseRoot), _config.ShortcutMove, _config.ShortcutCopy, _config.ShortcutGo, _config.ShortcutUndo,
            _config.CloseToTray, _config.IndexDailyUpdate, _config.IndexDailyTime, _config.Thumbnails).ShowDialog<GeneralSettingsResult?>(this);
        if (result is null) return false;
        if (_machineSettings.LoadError is not null &&
            await new MachineConfigRepairConfirmationDialog(_machineSettings.LoadError).ShowDialog<bool>(this) != true) return false;
        var previousIndexDirectory = _indexDirectory;
        var previousConfig = JsonSerializer.Deserialize<MacConfig>(JsonSerializer.SerializeToUtf8Bytes(_config, JsonOptions), JsonOptions)
            ?? throw new InvalidOperationException("No se pudo guardar una copia de los ajustes actuales.");
        var previousMachine = new MacMachineSettings
        {
            SharedFolder = _machineSettings.SharedFolder,
            Roots = new Dictionary<string, string>(_machineSettings.Roots, StringComparer.OrdinalIgnoreCase),
            Web = _machineSettings.Web.Copy(),
            ToggleWindowHotKey = _machineSettings.ToggleWindowHotKey,
            QuickCaptureHotKey = _machineSettings.QuickCaptureHotKey,
            ScreenshotHotKey = _machineSettings.ScreenshotHotKey,
            OpenFinderHotKey = _machineSettings.OpenFinderHotKey,
            StartAtLogin = _machineSettings.StartAtLogin,
            LaminaPdfText = _machineSettings.LaminaPdfText,
            LocalBases = _machineSettings.LocalBases.Select(local => local.Copy()).ToList(),
            LoadError = _machineSettings.LoadError,
        };
        var nextIndexDirectory = ResolveIndexDirectory(result.IndexDirectory);
        var nextInboxDirectory = ResolveInboxDirectory(result.InboxDirectory);
        var inboxPathError = InboxStorageService.Validate(nextInboxDirectory, _inboxDirectory, _dataDirectory, nextIndexDirectory,
            _config.Bases.Select(definition => definition.BaseRoot), result.WatchFolder, result.SharedFolder);
        if (inboxPathError is not null) { _status.Text = "Carpeta Inbox no válida: " + inboxPathError; return false; }
        var inboxPathChanged = !PathsEqual(nextInboxDirectory, _inboxDirectory);
        var inboxEntryCount = 0;
        try
        {
            if (inboxPathChanged && Directory.Exists(_inboxDirectory))
                inboxEntryCount = await Task.Run(() => InboxStorageService.CountContents(_inboxDirectory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { _status.Text = "No se pudo revisar el Inbox actual antes del cambio: " + ex.Message; return false; }
        var inboxChangeAction = inboxEntryCount == 0
            ? InboxChangeAction.KeepFiles
            : await new InboxChangeDialog(inboxEntryCount).ShowDialog<InboxChangeAction>(this);
        if (inboxChangeAction == InboxChangeAction.Cancel) return false;
        var indexPathChanged = !PathsEqual(nextIndexDirectory, _indexDirectory);
        IReadOnlyList<string> existingIndexes = Array.Empty<string>();
        if (indexPathChanged)
        {
            var error = IndexStorageService.Validate(nextIndexDirectory, _indexDirectory, _dataDirectory, nextInboxDirectory,
                _config.Bases.Select(definition => definition.BaseRoot), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (error is not null) { _status.Text = "Carpeta de índices no válida: " + error; return false; }
            existingIndexes = IndexStorageService.IndexFolders(_indexDirectory);
            if (existingIndexes.Count > 0 && await new IndexStorageMoveConfirmationDialog(existingIndexes.Count,
                    IndexStorageService.SizeOf(existingIndexes)).ShowDialog<bool>(this) != true) return false;
        }
        var watchFolderError = MacInboxFolderWatcher.Validate(result.WatchFolder, nextInboxDirectory, _dataDirectory, nextIndexDirectory,
            _config.Bases.Select(definition => definition.BaseRoot));
        if (watchFolderError is not null) { _status.Text = "Carpeta vigilada no válida: " + watchFolderError; return false; }
        result.Roots["Inbox"] = nextInboxDirectory;
        var missingKept = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.FeedPdfDirectory))
        {
            var outputDirectory = Path.GetFullPath(result.FeedPdfDirectory);
            if (!Directory.Exists(outputDirectory))
            {
                if (!SameSetting(result.FeedPdfDirectory, _config.FeedPdfDirectory)) { _status.Text = "La carpeta de PDF de feeds no existe."; return false; }
                missingKept.Add("la carpeta de PDF de feeds (" + outputDirectory + ")");
            }
            else if (new DirectoryInfo(outputDirectory).LinkTarget is not null)
            {
                _status.Text = "La carpeta de PDF no puede ser un enlace simbólico.";
                return false;
            }
            if (ContainsDirectorySymlink(outputDirectory, Path.GetPathRoot(outputDirectory)!))
            {
                _status.Text = "La ruta de salida de PDF no puede atravesar enlaces simbólicos.";
                return false;
            }
        }
        if (!string.IsNullOrWhiteSpace(result.CacheDirectory))
        {
            var cacheDirectory = Path.GetFullPath(result.CacheDirectory);
            if (!Directory.Exists(cacheDirectory))
            {
                // A missing cache folder that was already set (a synced folder being recreated, a disk not mounted) must not throw away every other setting
                if (!SameSetting(result.CacheDirectory, _config.CacheDirectory)) { _status.Text = "La carpeta de caché no existe."; return false; }
                missingKept.Add("la copia secundaria (" + cacheDirectory + ")");
            }
            else if (new DirectoryInfo(cacheDirectory).LinkTarget is not null || ContainsDirectorySymlink(cacheDirectory, Path.GetPathRoot(cacheDirectory)!))
            { _status.Text = "La carpeta de caché no puede atravesar enlaces simbólicos."; return false; }
        }
        if (!string.IsNullOrWhiteSpace(result.SharedFolder))
        {
            var sharedFolderError = MacWritableFolderPolicy.ValidateOutput(result.SharedFolder);
            if (sharedFolderError is not null) { _status.Text = "Carpeta compartida no válida: " + sharedFolderError; return false; }
        }
        SharedProfileData? existing = null;
        if (!string.IsNullOrWhiteSpace(result.SharedFolder) && File.Exists(SharedProfileService.SharedFile(result.SharedFolder)) && !result.ReplaceExistingSharedFile)
        {
            try { existing = SharedProfileService.Read(result.SharedFolder, result.Roots, _config.Bases,
                _config.OcrEnabled, _config.Audio, _config.PdfAnnotations, CaptureSharedOcrSettings()); }
            catch (Exception ex) { _status.Text = "No se cambió la sincronización: " + ex.Message; return false; }
            if (existing is null) return false;
            var sharedInboxError = InboxStorageService.Validate(nextInboxDirectory, _inboxDirectory, _dataDirectory, nextIndexDirectory,
                existing.Bases.Select(definition => definition.BaseRoot), result.WatchFolder, result.SharedFolder);
            if (sharedInboxError is not null) { _status.Text = "La configuración compartida entra en conflicto con el Inbox: " + sharedInboxError; return false; }
        }
        if (indexPathChanged)
        {
            if (!await _indexUpdateLock.WaitAsync(0))
            {
                _status.Text = "Espera a que termine la actualización de índices antes de cambiar su carpeta.";
                return false;
            }
            try
            {
                if (existingIndexes.Count > 0)
                {
                    var moved = await IndexStorageService.MoveAsync(_indexDirectory, nextIndexDirectory,
                        new Progress<string>(message => _status.Text = message), CancellationToken.None);
                    _status.Text = $"Se movieron {moved} índice(s) sin reindexar.";
                }
                Directory.CreateDirectory(nextIndexDirectory);
                _indexDirectory = nextIndexDirectory;
                _config.IndexDirectory = result.IndexDirectory;
                _lastTargets.Clear();
                _lastFolderPrefix = "";
                _lastSelectionScope = null;
                _hasSearchOrigin = false;
                _items.SelectedItem = null;
                if (_currentFolderPath is not null) ShowCurrentFolder();
            }
            catch (Exception ex)
            {
                _status.Text = "No se pudo cambiar la carpeta de índices: " + ex.Message + " La configuración anterior sigue activa.";
                return false;
            }
            finally { _indexUpdateLock.Release(); }
        }
        var previousInboxDirectory = _inboxDirectory;
        string? inboxChangeStatus = null;
        var previousStartAtLogin = _machineSettings.StartAtLogin;
        async Task<string?> RestoreBeforeSettingsSaveAsync()
        {
            _config = previousConfig;
            _machineSettings = previousMachine;
            _inboxDirectory = previousInboxDirectory;
            ConfigureSharedProfileWatcher();
            if (!PathsEqual(_indexDirectory, previousIndexDirectory))
            {
                try
                {
                    await IndexStorageService.MoveAsync(_indexDirectory, previousIndexDirectory,
                        new Progress<string>(message => _status.Text = message), CancellationToken.None);
                    _indexDirectory = previousIndexDirectory;
                }
                catch (Exception rollbackError) { return "No se pudo revertir la carpeta de índices: " + rollbackError.Message; }
            }
            try { SharedProfileService.SaveMachine(_dataDirectory, _machineSettings); }
            catch (Exception rollbackError) { return "No se pudo restaurar machine.json: " + rollbackError.Message; }
            _globalHotKeys?.Dispose();
            _globalHotKeys = new MacGlobalHotKeyService(HandleGlobalHotKey,
                _machineSettings.ToggleWindowHotKey, _machineSettings.QuickCaptureHotKey, _machineSettings.ScreenshotHotKey, _machineSettings.OpenFinderHotKey);
            Topmost = _config.AlwaysOnTop;
            _ocrProvider.Enabled = _config.OcrEnabled;
            _ocrProvider.Spanish = _config.OcrSpanish;
            _ocrProvider.English = _config.OcrEnglish;
            _ocrProvider.French = _config.OcrFrench;
            _ocrProvider.Active = MacOcrLanguages.Effective(_config.OcrActive, _config.OcrSpanish, _config.OcrEnglish, _config.OcrFrench);
            _ocrProvider.MaxPages = _config.OcrMaxPages;
            _ocrProvider.RenderWidth = _config.OcrRenderWidth;
            _ocrProvider.ScanThickness = _config.ScanThickness;
            _ocrProvider.ScanBackground = _config.ScanBackground;
            _ocrProvider.ScanRemoveSpecks = _config.ScanRemoveSpecks;
            UpdateOcrToggleLabel();
            return null;
        }
        _machineSettings.SharedFolder = result.SharedFolder;
        _readState = OpenReadState();
        _machineSettings.Roots = result.Roots;
        _machineSettings.Roots["Inbox"] = nextInboxDirectory;
        _machineSettings.ToggleWindowHotKey = result.ToggleWindowHotKey;
        _machineSettings.QuickCaptureHotKey = result.QuickCaptureHotKey;
        _machineSettings.ScreenshotHotKey = result.ScreenshotHotKey;
        _machineSettings.OpenFinderHotKey = result.OpenFinderHotKey;
        _machineSettings.StartAtLogin = result.StartAtLogin;
        _machineSettings.LoadError = null;
        ConfigureSharedProfileWatcher();
        try { SharedProfileService.SaveMachine(_dataDirectory, _machineSettings); }
        catch (Exception ex)
        {
            var rollbackError = await RestoreBeforeSettingsSaveAsync();
            _status.Text = "No se pudieron guardar los ajustes de sincronización: " + ex.Message +
                (rollbackError is null ? " Se restauraron los ajustes anteriores." : " " + rollbackError);
            return false;
        }
        if (result.StartAtLogin != previousStartAtLogin)
        {
            try
            {
                var executable = Environment.ProcessPath ?? throw new InvalidOperationException("No se pudo determinar el ejecutable actual.");
                await MacLaunchAtLoginService.ApplyAsync(result.StartAtLogin, executable, AppContext.BaseDirectory, _dataDirectory);
                MacAppLog.Info("Inicio de sesión automático: " + (result.StartAtLogin ? "activado" : "desactivado") + ".");
            }
            catch (Exception ex)
            {
                MacAppLog.Error("Inicio de sesión automático: no se pudo " + (result.StartAtLogin ? "activar" : "desactivar") + ": " + ex);
                try { await MacLaunchAtLoginService.ApplyAsync(previousStartAtLogin, Environment.ProcessPath ?? "", AppContext.BaseDirectory, _dataDirectory); } catch { }
                var rollbackError = await RestoreBeforeSettingsSaveAsync();
                _status.Text = "No se pudo actualizar el inicio de sesión automático: " + ex.Message +
                    (rollbackError is null ? " Se restauraron los ajustes anteriores." : " " + rollbackError);
                return false;
            }
        }
        _config.TranslatorAppPath = result.TranslatorPath;
        _config.SuggestFolders = result.SuggestFolders;
        _config.FeedPdfDirectory = result.FeedPdfDirectory;
        _config.CacheDirectory = result.CacheDirectory;
        _config.FeedOldestFirst = result.FeedOldestFirst;
        _config.FeedAutoReadOnNext = result.FeedAutoReadOnNext;
        _config.CloseToTray = result.CloseToTray;
        _config.IndexDailyUpdate = result.IndexDailyUpdate;
        _config.IndexDailyTime = result.IndexDailyTime;
        _config.Thumbnails = result.Thumbnails;
        _config.ShortcutMove = result.ShortcutMove;
        _config.ShortcutCopy = result.ShortcutCopy;
        _config.ShortcutGo = result.ShortcutGo;
        _config.ShortcutUndo = result.ShortcutUndo;
        _config.WatchFolder = result.WatchFolder;
        _config.InboxDirectory = result.InboxDirectory;
        if (inboxPathChanged)
        {
            _inboxFolderWatcher?.Dispose(); _inboxFolderWatcher = null;
            _arrivals?.Stop(); _arrivals?.Forget();
        }
        _inboxDirectory = nextInboxDirectory;
        _globalHotKeys?.Dispose();
        _globalHotKeys = new MacGlobalHotKeyService(HandleGlobalHotKey,
            _machineSettings.ToggleWindowHotKey, _machineSettings.QuickCaptureHotKey, _machineSettings.ScreenshotHotKey, _machineSettings.OpenFinderHotKey);
        if (_globalHotKeys.RegistrationErrors.Count > 0)
            _status.Text = "Ajustes guardados. Atajos globales: " + string.Join(" ", _globalHotKeys.RegistrationErrors);
        if (existing is not null)
        {
            ApplySharedProfile(existing);
            _ocrProvider.Enabled = _config.OcrEnabled;
            UpdateOcrToggleLabel();
        }
        else
        {
            // Replacing an existing shared file is an explicit choice in the dialog.
            // Capture its current revision so ordinary saves still detect later edits.
            _sharedProfileFingerprint = result.ReplaceExistingSharedFile && !string.IsNullOrWhiteSpace(result.SharedFolder)
                ? SharedProfileService.Fingerprint(result.SharedFolder)
                : null;
            _sharedBaseline = null; // replacing the file publishes this Mac's settings whole
        }
        _suspendSharedWrite = existing is not null;
        try { SaveConfig(); }
        catch (Exception ex)
        {
            var rollbackError = await RestoreBeforeSettingsSaveAsync();
            if (inboxPathChanged) { ConfigureInboxFolderWatcher(); ConfigureInboxRuleWatcher(); }
            _status.Text = "No se guardaron los ajustes: " + ex.Message +
                (rollbackError is null ? " Se restauró la configuración anterior." : " " + rollbackError);
            return false;
        }
        finally { _suspendSharedWrite = false; }
        UpdateShortcutTooltips();
        RefreshNativeMenuShortcuts();
        if (inboxPathChanged && inboxChangeAction == InboxChangeAction.MoveFiles)
        {
            try
            {
                var relocation = await Task.Run(() => InboxStorageService.MoveContentsWithReadPolicy(
                    previousInboxDirectory, nextInboxDirectory, CanCopyManagedSource));
                inboxChangeStatus = relocation.Errors.Count == 0
                    ? $"Inbox cambiado y {relocation.Moved} elemento(s) trasladados."
                    : $"Inbox cambiado; {relocation.Moved} elemento(s) trasladados y {relocation.Errors.Count} permanecen en {previousInboxDirectory}. {relocation.Errors[0]}";
            }
            catch (Exception ex) { inboxChangeStatus = "El Inbox nuevo está activo, pero no se completó el traslado; los originales siguen en " + previousInboxDirectory + ". " + ex.Message; }
        }
        else if (inboxPathChanged && inboxEntryCount > 0)
            inboxChangeStatus = $"Inbox cambiado. {inboxEntryCount} elemento(s) permanecen en {previousInboxDirectory}.";
        ConfigureInboxFolderWatcher();
        ConfigureInboxRuleWatcher();
        RefreshTree();
        UpdateSharedProfileReloadMenuState();
        RefreshNativeMenuShortcuts();
        if (inboxPathChanged && _currentFolderPath is not null && IsWithinRoot(_currentFolderPath, previousInboxDirectory))
        {
            _currentFolderPath = nextInboxDirectory;
            _currentDefinition = null;
            ShowCurrentFolder();
        }
        if (_sharedWriteFailed) return false;
        _sharedProfileStatus = string.IsNullOrWhiteSpace(result.SharedFolder)
            ? "La sincronización de configuración está desactivada en este Mac."
            : existing is not null
                ? "Configuración compartida cargada. Las siguientes modificaciones se sincronizarán."
                : "Configuración de este Mac sincronizada en scrinium-shared.json.";
        _status.Text = _sharedProfileStatus;
        if (inboxChangeStatus is not null) _status.Text = inboxChangeStatus;
        if (missingKept.Count > 0)
        {
            var warning = "Ajustes guardados, pero no existe " + string.Join(" ni ", missingKept) + ": no se copiará nada ahí hasta que vuelva a estar.";
            MacAppLog.Warn(warning);
            _status.Text = warning;
        }
        return true;
    }

    /// <summary>The same folder setting as before, so a folder that has gone missing is not a new choice to refuse.</summary>
    private static bool SameSetting(string chosen, string current) =>
        string.IsNullOrWhiteSpace(current) ? string.IsNullOrWhiteSpace(chosen) :
        !string.IsNullOrWhiteSpace(chosen) && PathsEqual(Path.GetFullPath(chosen), Path.GetFullPath(current));
}
