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
    private void MirrorGeneratedFile(string path, bool overwrite = false) =>
        MirrorGeneratedFile(path, overwrite, mirrorToConfiguredCache: true);

    private void MirrorAudioGeneratedFile(string path, bool isCleanAudio, bool mirrorToConfiguredCache) =>
        MirrorGeneratedFile(path, isCleanAudio, mirrorToConfiguredCache);

    private void MirrorGeneratedFile(string path, bool overwrite, bool mirrorToConfiguredCache)
    {
        if (!File.Exists(path)) return;
        QueueIndexRefreshForPath(path);
        if (!mirrorToConfiguredCache || string.IsNullOrWhiteSpace(_config.CacheDirectory)) return;
        try
        {
            // The cache may be inside a base, as in Anaquel for Windows (it is the usual place: what lands there gets indexed)
            var folder = Path.GetFullPath(_config.CacheDirectory);
            if (new DirectoryInfo(folder).LinkTarget is not null || ContainsDirectorySymlink(folder, Path.GetPathRoot(folder)!))
            {
                MacAppLog.Warn("Copia en la caché omitida: la carpeta atraviesa un enlace simbólico (" + folder + ").");
                return;
            }
            var copy = MacCacheMirror.Copy(folder, path, overwrite);
            if (copy is not null) MacAppLog.Info("Copia en la caché: " + copy);
        }
        catch (Exception ex) { MacAppLog.Warn("Copia en la caché omitida (" + Path.GetFileName(path) + "): " + ex.Message); }
    }

    private void LoadSharedProfile()
    {
        if (string.IsNullOrWhiteSpace(_machineSettings.SharedFolder)) return;
        try
        {
            var shared = SharedProfileService.Read(_machineSettings.SharedFolder, _machineSettings.Roots, _config.Bases,
                _config.OcrEnabled, _config.Audio, _config.PdfAnnotations, CaptureSharedOcrSettings());
            if (shared is null)
            {
                _sharedProfileFingerprint = null;
                _sharedBaseline = null;
                _sharedProfileStatus = "La carpeta compartida todavía no tiene scrinium-shared.json.";
                return;
            }
            var inboxError = InboxStorageService.Validate(_inboxDirectory, Path.Combine(_dataDirectory, "Inbox"), _dataDirectory,
                _indexDirectory, shared.Bases.Select(definition => definition.BaseRoot), _config.WatchFolder, _machineSettings.SharedFolder);
            if (inboxError is not null) { _sharedProfileStatus = "No se cargaron las bases compartidas porque entrarían en conflicto con el Inbox local: " + inboxError; return; }
            ApplySharedProfile(shared);
            _sharedProfileStatus = $"Configuración compartida cargada: {_config.Bases.Count} base(s), {_config.Feeds.Count} feed(s).";
        }
        catch (Exception ex) { _sharedProfileStatus = "No se pudo cargar la configuración compartida: " + ex.Message; }
    }

    private async Task ReloadSharedProfileAsync()
    {
        var folder = _machineSettings.SharedFolder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            _status.Text = "Configura primero una carpeta sincronizada en Ajustes.";
            return;
        }

        SharedProfileData? shared;
        try
        {
            shared = SharedProfileService.Read(folder, _machineSettings.Roots, _config.Bases,
                _config.OcrEnabled, _config.Audio, _config.PdfAnnotations, CaptureSharedOcrSettings());
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo leer la configuración compartida: " + ex.Message;
            return;
        }
        if (shared is null)
        {
            _status.Text = "La carpeta compartida todavía no tiene scrinium-shared.json.";
            return;
        }

        var inboxError = InboxStorageService.Validate(_inboxDirectory, Path.Combine(_dataDirectory, "Inbox"), _dataDirectory,
            _indexDirectory, shared.Bases.Select(definition => definition.BaseRoot), _config.WatchFolder, folder);
        if (inboxError is not null)
        {
            _status.Text = "No se cargó el perfil compartido porque entra en conflicto con el Inbox local: " + inboxError;
            return;
        }
        if (await new SharedProfileReloadConfirmationDialog(shared.Bases.Count, shared.Feeds.Count,
                shared.AutoRules.Count).ShowDialog<bool>(this) != true) return;
        var previousConfig = JsonSerializer.Deserialize<MacConfig>(JsonSerializer.SerializeToUtf8Bytes(_config, JsonOptions), JsonOptions)
            ?? throw new InvalidOperationException("No se pudo guardar una copia local de los ajustes.");
        var previousFingerprint = _sharedProfileFingerprint;
        var previousBaseline = _sharedBaseline;
        var previousSharedStatus = _sharedProfileStatus;
        if (!await _indexUpdateLock.WaitAsync(0))
        {
            _status.Text = "Espera a que termine la actualización de índices antes de cargar la configuración compartida.";
            return;
        }

        try
        {
            // The cloud file may have changed while the confirmation dialog was open.
            var latest = SharedProfileService.Read(folder, _machineSettings.Roots, _config.Bases,
                _config.OcrEnabled, _config.Audio, _config.PdfAnnotations, CaptureSharedOcrSettings());
            if (latest is null || !string.Equals(latest.SourceFingerprint, shared.SourceFingerprint, StringComparison.Ordinal))
            {
                _status.Text = "El archivo compartido cambió durante la confirmación. Vuelve a cargarlo para revisar la versión nueva.";
                return;
            }

            ApplySharedProfile(latest);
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

            _suspendSharedWrite = true;
            try { SaveConfig(); }
            finally { _suspendSharedWrite = false; }
            RefreshTree();
            UpdateSharedProfileReloadMenuState();
            _sharedProfileStatus = $"Configuración compartida cargada: {_config.Bases.Count} base(s), {_config.Feeds.Count} feed(s).";
            _status.Text = _sharedProfileStatus;
            MacAppLog.Info("Configuración compartida recargada explícitamente.");
        }
        catch (Exception ex)
        {
            _config = previousConfig;
            _sharedProfileFingerprint = previousFingerprint;
            _sharedBaseline = previousBaseline;
            _sharedProfileStatus = previousSharedStatus;
            ApplyExtractionSettings(_config.Extraction);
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
            _suspendSharedWrite = true;
            try { SaveConfig(); } catch { }
            finally { _suspendSharedWrite = false; }
            RefreshTree();
            _status.Text = "No se pudo aplicar la configuración compartida; se conservó la configuración local. " + ex.Message;
        }
        finally
        {
            _suspendSharedWrite = false;
            _indexUpdateLock.Release();
        }
    }

    private void UpdateSharedProfileReloadMenuState()
    {
        if (_reloadSharedProfileMenuItem is null) return;
        var folder = _machineSettings.SharedFolder;
        string? fingerprint;
        try { fingerprint = string.IsNullOrWhiteSpace(folder) ? null : SharedProfileService.Fingerprint(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MacAppLog.Warn("No se pudo consultar la revisión de la configuración compartida: " + ex.Message);
            _reloadSharedProfileMenuItem.Header = "Cargar configuración compartida… (no disponible)";
            _reloadSharedProfileMenuItem.IsEnabled = false;
            return;
        }
        var changed = fingerprint is not null && !string.Equals(fingerprint, _sharedProfileFingerprint, StringComparison.Ordinal);
        var missing = !string.IsNullOrWhiteSpace(folder) && fingerprint is null;
        _reloadSharedProfileMenuItem.Header = changed
            ? "Cargar configuración compartida… (hay cambios)"
            : missing ? "Configuración compartida no disponible" : "Cargar configuración compartida…";
        _reloadSharedProfileMenuItem.IsEnabled = fingerprint is not null;
    }

    private void ConfigureSharedProfileWatcher()
    {
        _sharedProfileWatcher?.Dispose();
        _sharedProfileWatcher = null;
        if (string.IsNullOrWhiteSpace(_machineSettings.SharedFolder)) return;

        var watchedFolder = Path.GetFullPath(_machineSettings.SharedFolder);
        _sharedProfileWatcher = new MacSharedProfileWatcher(watchedFolder, () => Dispatcher.UIThread.Post(() =>
        {
            if (_shutdownCleanupTask is not null) return;
            if (string.IsNullOrWhiteSpace(_machineSettings.SharedFolder) ||
                !PathSemantics.PathsEqual(watchedFolder, _machineSettings.SharedFolder)) return;
            UpdateSharedProfileReloadMenuState();
        }));
    }

    private void ApplySharedProfile(SharedProfileData shared)
    {
        _sharedProfileFingerprint = shared.SourceFingerprint;
        _config.Bases = WithLocalBases(shared.Bases, _config.Bases);
        _config.BaseGroups = shared.BaseGroups;
        BaseGrouping.AddLocal(_config.BaseGroups, _machineSettings.LocalBases);
        _config.FavoriteFolders = shared.FavoriteFolders;
        _config.SavedSearches = shared.SavedSearches.Select(search => new SavedSearch
        {
            Name = search.Name, Query = search.Query,
            BaseRoot = string.IsNullOrWhiteSpace(search.Base) ? null : search.Base,
            FolderPath = string.IsNullOrWhiteSpace(search.Folder) ? null : search.Folder,
            Group = search.Group,
        }).ToList();
        _config.Feeds = shared.Feeds;
        _config.FeedOldestFirst = shared.FeedOldestFirst;
        _config.FeedAutoReadOnNext = shared.FeedAutoReadOnNext;
        _config.FeedCustomCss = shared.FeedCustomCss;
        _config.FeedProfile = GetFeedPdfProfile(shared.FeedProfile).Name;
        _config.FeedPdfDirectory = shared.FeedPdfDirectory;
        _config.FeedSummaryDirectory = shared.FeedSummaryDirectory;
        _config.CacheDirectory = shared.CacheDirectory;
        _config.SuggestFolders = shared.SuggestFolders;
        _config.AiSummaryPrompt = shared.SummaryPrompt;
        _config.AiTranslationPrompt = shared.TranslationPrompt;
        _config.Extraction = shared.Extraction;
        _config.ArchiveFolder = shared.ArchiveFolder;
        _config.ArchiveSubfolder = shared.ArchiveSubfolder;
        _config.AutoRules = shared.AutoRules;
        _config.PdfAnnotations = shared.PdfAnnotations.Copy();
        ApplyExtractionSettings(_config.Extraction);
        var localToolsFolder = _config.Audio.ToolsFolder;
        _config.Audio = shared.Audio.Copy();
        _config.Audio.ToolsFolder = localToolsFolder;
        _config.OcrEnabled = shared.OcrEnabled;
        _config.OcrSpanish = shared.OcrSpanish;
        _config.OcrEnglish = shared.OcrEnglish;
        _config.OcrFrench = shared.OcrFrench;
        _config.OcrActive = shared.OcrActive;
        _config.OcrMaxPages = shared.OcrMaxPages;
        _config.OcrRenderWidth = shared.OcrRenderWidth;
        _config.ScanThickness = shared.ScanThickness;
        _config.ScanBackground = shared.ScanBackground;
        _config.ScanRemoveSpecks = shared.ScanRemoveSpecks;
        // What this Mac now has accounted for: the base for publishing only its own later changes
        try { _sharedBaseline = SharedProfileService.Snapshot(_machineSettings.Roots, CaptureSharedProfile()); }
        catch (Exception ex) { _sharedBaseline = null; MacAppLog.Warn("No se pudo fijar la base de la configuración compartida: " + ex.Message); }
    }

    /// <summary>
    /// The shared file only brings the shared bases: the bases of this Mac only go back after the base they followed before (first if none), with their options.
    /// </summary>
    private List<IndexDefinition> WithLocalBases(List<IndexDefinition> shared, List<IndexDefinition> before)
    {
        var result = shared.ToList();
        for (var index = 0; index < before.Count; index++)
        {
            var definition = before[index];
            if (!IsLocalBase(definition.BaseRoot) || result.Any(item => PathSemantics.PathsEqual(item.BaseRoot, definition.BaseRoot))) continue;
            var at = 0;
            for (var previous = index - 1; previous >= 0; previous--)
            {
                var found = result.FindIndex(item => PathSemantics.PathsEqual(item.BaseRoot, before[previous].BaseRoot));
                if (found >= 0) { at = found + 1; break; }
            }
            result.Insert(at, definition);
        }
        return result;
    }

    private bool IsLocalBase(string root) => _machineSettings.LocalBases.Any(local => PathSemantics.PathsEqual(local.Path, root));

    /// <summary>Makes a base of this Mac only, or shared again; machine.json keeps the list (and the names, for the other tools of this computer).</summary>
    private void SetBaseLocal(IndexDefinition definition, bool local)
    {
        _machineSettings.LocalBases.RemoveAll(item => PathSemantics.PathsEqual(item.Path, definition.BaseRoot));
        if (local) _machineSettings.LocalBases.Add(new LocalBase { Path = definition.BaseRoot });
        _localBasesDirty = true;
    }

    private bool _localBasesDirty;

    /// <summary>The names of the local bases in machine.json follow those of the definitions; written only when something changed.</summary>
    private void SaveLocalBases()
    {
        var wanted = _machineSettings.LocalBases
            .Where(local => _config.Bases.Any(definition => PathSemantics.PathsEqual(definition.BaseRoot, local.Path)))
            .Select(local =>
            {
                var definition = _config.Bases.First(item => PathSemantics.PathsEqual(item.BaseRoot, local.Path));
                var name = definition.Name == BaseNaming.FolderName(definition.BaseRoot) ? null : definition.Name;
                return new LocalBase { Path = local.Path, Name = name, Group = BaseGrouping.Of(_config.BaseGroups, local.Path)?.Name };
            }).ToList();
        if (!_localBasesDirty && JsonSerializer.Serialize(wanted) == JsonSerializer.Serialize(_machineSettings.LocalBases)) return;
        _machineSettings.LocalBases = wanted;
        _localBasesDirty = false;
        try { SharedProfileService.SaveMachine(_dataDirectory, _machineSettings); }
        catch (Exception ex) { MacAppLog.Warn("No se pudieron guardar las bases de este Mac: " + ex.Message); }
    }

    private SharedProfileData CaptureSharedProfile() => new()
    {
        Bases = _config.Bases,
        BaseGroups = _config.BaseGroups,
        LocalBaseRoots = _machineSettings.LocalBases.Select(local => local.Path).ToList(),
        FavoriteFolders = _config.FavoriteFolders,
        SavedSearches = _config.SavedSearches.Select(search => new SharedSavedSearch
        {
            Name = search.Name, Query = search.Query,
            Base = string.Equals(search.BaseRoot, "{Inbox}", StringComparison.Ordinal) ? _inboxDirectory : search.BaseRoot ?? "",
            Folder = search.FolderPath ?? "",
            Group = search.Group,
        }).ToList(),
        Feeds = _config.Feeds,
        FeedOldestFirst = _config.FeedOldestFirst,
        FeedAutoReadOnNext = _config.FeedAutoReadOnNext,
        FeedCustomCss = _config.FeedCustomCss,
        FeedProfile = _config.FeedProfile,
        FeedPdfDirectory = _config.FeedPdfDirectory,
        FeedSummaryDirectory = _config.FeedSummaryDirectory,
        CacheDirectory = _config.CacheDirectory,
        SuggestFolders = _config.SuggestFolders,
        SummaryPrompt = _config.AiSummaryPrompt,
        TranslationPrompt = _config.AiTranslationPrompt,
        Extraction = _config.Extraction,
        ArchiveFolder = _config.ArchiveFolder,
        ArchiveSubfolder = _config.ArchiveSubfolder,
        AutoRules = _config.AutoRules,
        PdfAnnotations = _config.PdfAnnotations.Copy(),
        Audio = _config.Audio,
        OcrEnabled = _config.OcrEnabled,
        OcrSpanish = _config.OcrSpanish,
        OcrEnglish = _config.OcrEnglish,
        OcrFrench = _config.OcrFrench,
        OcrActive = _config.OcrActive,
        OcrMaxPages = _config.OcrMaxPages,
        OcrRenderWidth = _config.OcrRenderWidth,
        ScanThickness = _config.ScanThickness,
        ScanBackground = _config.ScanBackground,
        ScanRemoveSpecks = _config.ScanRemoveSpecks,
    };

    private SharedOcrSettings CaptureSharedOcrSettings() => new()
    {
        AutoOnIndex = _config.OcrEnabled,
        Spanish = _config.OcrSpanish,
        English = _config.OcrEnglish,
        French = _config.OcrFrench,
        Active = _config.OcrActive,
        MaxPages = _config.OcrMaxPages,
        RenderWidth = _config.OcrRenderWidth,
        ScanThickness = _config.ScanThickness,
        ScanBackground = _config.ScanBackground,
        ScanRemoveSpecks = _config.ScanRemoveSpecks,
    };
}
