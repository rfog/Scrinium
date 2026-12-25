using Scrinium.Core;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using Scrinium.Feeds;
using Scrinium.Search;

namespace Anaquel.Mac;

/// <summary>This Mac's machine.json: the core's <see cref="MachineSettings"/> (shared folder, aliases, web) plus what only this app keeps.</summary>
internal sealed class MacMachineSettings : MachineSettings
{
    public string ToggleWindowHotKey { get; set; } = "Control+Option+Shift+W";
    public string QuickCaptureHotKey { get; set; } = "Control+Option+Shift+N";
    public string ScreenshotHotKey { get; set; } = "Control+Option+Shift+P";

    /// <summary>Opens a new Finder window from any app, like Win+E in Windows. Empty = no shortcut.</summary>
    public string OpenFinderHotKey { get; set; } = DefaultOpenFinderHotKey;
    public const string DefaultOpenFinderHotKey = "Command+E";
    public bool StartAtLogin { get; set; }
}

internal sealed class SharedProfileData
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SourceFingerprint { get; set; }

    public List<IndexDefinition> Bases { get; set; } = new();

    /// <summary>With the bases of this Mac only too; <see cref="ToSettings"/> leaves them out.</summary>
    public List<BaseGroup> BaseGroups { get; set; } = new();

    /// <summary>Roots of the bases in <see cref="Bases"/> that are of this Mac only (machine.json): they and their names are never published.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<string> LocalBaseRoots { get; set; } = new();

    public List<string> FavoriteFolders { get; set; } = new();
    public List<SharedSavedSearch> SavedSearches { get; set; } = new();
    public List<FeedSource> Feeds { get; set; } = new();
    public bool FeedOldestFirst { get; set; } = true;
    public bool FeedAutoReadOnNext { get; set; }
    public string FeedCustomCss { get; set; } = "";
    public string FeedProfile { get; set; } = "A4";
    public string FeedPdfDirectory { get; set; } = "";
    public string FeedSummaryDirectory { get; set; } = "";
    public string CacheDirectory { get; set; } = "";
    public bool SuggestFolders { get; set; } = true;
    public string SummaryPrompt { get; set; } = FeedSummaryPrompt.Default;
    public string TranslationPrompt { get; set; } = FeedTranslationPrompt.Default;
    public ExtractionSettings Extraction { get; set; } = new();
    public string ArchiveFolder { get; set; } = "";
    public string ArchiveSubfolder { get; set; } = "scraps";
    public List<AutoRule> AutoRules { get; set; } = new();
    public MacPdfAnnotationSettings PdfAnnotations { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public bool OcrEnabled { get; set; }
    public bool OcrSpanish { get; set; } = true;
    public bool OcrEnglish { get; set; } = true;
    public bool OcrFrench { get; set; } = true;
    public List<string>? OcrActive { get; set; }
    public int OcrMaxPages { get; set; }
    public int OcrRenderWidth { get; set; } = 2000;
    public int ScanThickness { get; set; } = 1;
    public int ScanBackground { get; set; } = 1;
    public bool ScanRemoveSpecks { get; set; } = true;
}

internal sealed class SharedOcrSettings
{
    public bool AutoOnIndex { get; set; }
    public bool Spanish { get; set; } = true;
    public bool English { get; set; } = true;
    public bool French { get; set; } = true;
    public int MaxPages { get; set; }
    public int RenderWidth { get; set; } = 2000;
    public int ScanThickness { get; set; } = 1;
    public int ScanBackground { get; set; } = 1;
    public bool ScanRemoveSpecks { get; set; } = true;
    /// <summary>Active OCR languages (two-letter keys), as Anaquel for Windows 1.24.0 keeps them; null in older files.</summary>
    public List<string>? Active { get; set; }
}

internal sealed class SharedSavedSearch
{
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
    public string Base { get; set; } = "";
    public string Folder { get; set; } = "";
    public string? Group { get; set; }
}

internal static class SharedProfileService
{
    private const string SharedFileName = SharedConfigStore.FileName;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static MacMachineSettings LoadMachine(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, "machine.json");
        var loaded = MacConfigStore.ReadOrDefault(path, new MacMachineSettings(), "machine.json");
        var settings = loaded.Value;
        settings.LoadError = loaded.Error;
        settings.Roots = new Dictionary<string, string>(settings.Roots ?? new(), StringComparer.OrdinalIgnoreCase);
        settings.Web ??= new WebSettings();
        settings.Web.PublishedIndexes ??= new List<string>();
        settings.Web.PasswordHash ??= "";
        settings.ToggleWindowHotKey ??= "Control+Option+Shift+W";
        settings.QuickCaptureHotKey ??= "Control+Option+Shift+N";
        settings.ScreenshotHotKey ??= "Control+Option+Shift+P";
        settings.OpenFinderHotKey ??= MacMachineSettings.DefaultOpenFinderHotKey;
        settings.FolderPairs = (settings.FolderPairs ?? new List<FolderPair>()).Where(pair => pair is not null && !string.IsNullOrWhiteSpace(pair.Id)).ToList();
        return settings;
    }

    public static void SaveMachine(string dataDirectory, MacMachineSettings settings)
    {
        var path = Path.Combine(dataDirectory, "machine.json");
        MacConfigStore.WriteMachine(path, JsonSerializer.Serialize(settings, JsonOptions), settings.LoadError);
        settings.LoadError = null;
    }

    public static string SharedFile(string folder) => Path.Combine(folder, SharedFileName);

    // The file itself (reading, merging, atomic writing) is SharedConfigStore in the core. What is here is what only this Mac knows: how its settings
    // map to SharedSettings, the checks it makes before loading or publishing, and coordinated access to the file for the sync clients.

    private static T? Reshape<T>(object? value) where T : class =>
        value is null ? null : JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value));

    private static SharedConfigStore NewStore() => new(MacSharedFileIO.Instance);

    private static MachineSettings AsMachine(string folder, IReadOnlyDictionary<string, string> roots) =>
        new() { SharedFolder = folder, Roots = new Dictionary<string, string>(roots, StringComparer.OrdinalIgnoreCase) };

    public static SharedProfileData? Read(string folder, IReadOnlyDictionary<string, string> roots, IEnumerable<IndexDefinition>? localBases = null,
        bool localOcrEnabled = false, AudioSettings? localAudio = null,
        MacPdfAnnotationSettings? localPdfAnnotations = null, SharedOcrSettings? localOcrSettings = null)
    {
        var file = SharedFile(folder);
        var sourceBytes = MacSharedFileAccess.ReadBytes(file);
        if (sourceBytes is null) return null;
        var root = JsonNode.Parse(sourceBytes) as JsonObject ?? throw new InvalidDataException("El archivo compartido está vacío o no es válido.");
        bool Has(string key) => root[key] is not null;
        var payload = JsonSerializer.Deserialize<SharedSettings>(sourceBytes) ?? throw new InvalidDataException("El archivo compartido está vacío o no es válido.");
        if (payload.Version != 1) throw new InvalidDataException($"La versión {payload.Version} del perfil compartido no es compatible.");
        var bases = payload.Bases ?? throw new InvalidDataException("El campo Bases del perfil compartido debe ser una lista.");
        var favorites = payload.FavoriteFolders ?? throw new InvalidDataException("El campo FavoriteFolders del perfil compartido debe ser una lista.");
        var searches = payload.SavedSearches ?? throw new InvalidDataException("El campo SavedSearches del perfil compartido debe ser una lista.");
        var feeds = payload.FeedSources ?? throw new InvalidDataException("El campo FeedSources del perfil compartido debe ser una lista.");
        if (bases.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("Bases contiene una ruta vacía.");
        if (favorites.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("FavoriteFolders contiene una ruta vacía.");
        if (searches.Any(search => search is null)) throw new InvalidDataException("SavedSearches contiene una entrada nula.");
        if (feeds.Any(feed => feed is null)) throw new InvalidDataException("FeedSources contiene una entrada nula.");
        if (payload.CloudManagedBases?.Any(string.IsNullOrWhiteSpace) == true)
            throw new InvalidDataException("CloudManagedBases contiene una ruta vacía.");
        if (payload.Rules?.Items?.Any(rule => rule is null) == true)
            throw new InvalidDataException("Rules.Items contiene una regla nula.");
        var data = new SharedProfileData { SourceFingerprint = Fingerprint(sourceBytes) };
        var cloudManagedBases = payload.CloudManagedBases?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (cloudManagedBases is not null && cloudManagedBases.Except(bases, StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException("CloudManagedBases contiene una base que no aparece en Bases.");
        var localDefinitions = localBases?.ToList() ?? new List<IndexDefinition>();
        foreach (var portableRoot in bases)
        {
            var baseRoot = Resolve(portableRoot, roots);
            var source = localDefinitions.FirstOrDefault(definition =>
                PathSemantics.PathsEqual(definition.BaseRoot, baseRoot) ||
                string.Equals(definition.PortableId, portableRoot, StringComparison.OrdinalIgnoreCase));
            var definition = source is null ? new IndexDefinition { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(baseRoot)) } : Clone(source);
            // The name comes from the shared file once it has names (2.17); a file without them keeps the one this Mac gave, which the next write publishes
            if (Has("BaseNames") || source is null) definition.Name = BaseNaming.DisplayName(baseRoot, BaseNaming.Lookup(payload.BaseNames, portableRoot));
            definition.BaseRoot = baseRoot;
            definition.PortableId = portableRoot;
            if (cloudManagedBases is not null) definition.TreatAsCloudManaged = cloudManagedBases.Contains(portableRoot);
            data.Bases.Add(definition);
        }
        data.BaseGroups = BaseGrouping.Clean(payload.BaseGroups, bases, path => Resolve(path, roots));
        data.FavoriteFolders = favorites.Select(path => Resolve(path, roots)).ToList();
        data.SavedSearches = searches.Select(search => new SharedSavedSearch
        {
            Name = search.Name, Query = search.Query,
            Base = string.IsNullOrWhiteSpace(search.Base) ? "" : Resolve(search.Base, roots),
            Folder = string.IsNullOrWhiteSpace(search.Folder) ? "" : Resolve(search.Folder, roots),
            Group = search.Group,
        }).ToList();
        data.Feeds = feeds;
        data.FeedOldestFirst = payload.FeedOldestFirst;
        data.FeedAutoReadOnNext = payload.FeedAutoReadOnNext;
        data.FeedCustomCss = payload.FeedCustomCss;
        data.FeedProfile = payload.FeedProfile;
        data.FeedPdfDirectory = string.IsNullOrWhiteSpace(payload.FeedPdfFolder) ? "" : Resolve(payload.FeedPdfFolder, roots);
        data.FeedSummaryDirectory = string.IsNullOrWhiteSpace(payload.FeedSummaryFolder) ? "" : Resolve(payload.FeedSummaryFolder, roots);
        data.CacheDirectory = string.IsNullOrWhiteSpace(payload.CacheFolder) ? "" : Resolve(payload.CacheFolder, roots);
        data.SuggestFolders = payload.SuggestFolders;
        data.SummaryPrompt = payload.SummaryPrompt ?? FeedSummaryPrompt.Default;
        data.TranslationPrompt = FeedTranslationPrompt.Custom(payload.TranslationPrompt) ?? FeedTranslationPrompt.Default;
        data.Extraction = Reshape<ExtractionSettings>(payload.Search) ?? new ExtractionSettings();
        data.ArchiveFolder = string.IsNullOrWhiteSpace(payload.Rules?.ArchiveFolder)
            ? ""
            : Resolve(payload.Rules.ArchiveFolder, roots);
        data.ArchiveSubfolder = string.IsNullOrWhiteSpace(payload.Rules?.ArchiveSubfolder)
            ? "scraps"
            : payload.Rules.ArchiveSubfolder;
        data.AutoRules = payload.Rules?.Items?.Select(rule => Reshape<AutoRule>(rule)!).ToList() ?? new List<AutoRule>();
        foreach (var rule in data.AutoRules)
            if (rule.Action != "Rename" && !string.IsNullOrWhiteSpace(rule.Destination))
                rule.Destination = Resolve(rule.Destination, roots);
        var archiveIssue = MacArchiveByDateService.Validate(data.ArchiveFolder, data.ArchiveSubfolder,
            data.Bases.Select(definition => definition.BaseRoot));
        if (archiveIssue is not null) throw new InvalidDataException("La regla de archivo compartida no es válida: " + archiveIssue);
        data.PdfAnnotations = localPdfAnnotations?.Copy() ?? new MacPdfAnnotationSettings();
        var sharedPdf = Has("PdfAnnotations") ? payload.PdfAnnotations : null;
        if (sharedPdf is not null)
        {
            var highlightColors = MacPdfHighlightPalette.Normalize(sharedPdf.HighlightColors);
            var highlight = MacPdfHighlightPalette.SelectKey(sharedPdf.HighlightDefault, highlightColors);
            data.PdfAnnotations = new MacPdfAnnotationSettings
            {
                HighlightColor = highlight,
                HighlightColors = highlightColors,
                NoteTextColor = NormalizeSharedNoteColor(sharedPdf.TextColor),
                NoteFontSize = sharedPdf.TextSize is >= 8 and <= 36 ? sharedPdf.TextSize : 13,
                InkColor = MacPdfAnnotationSettingsDialog.InkColors.Contains(sharedPdf.InkColor ?? "", StringComparer.OrdinalIgnoreCase) ||
                           MacPdfHighlightPalette.IsHexColor(sharedPdf.InkColor)
                    ? sharedPdf.InkColor!
                    : localPdfAnnotations?.InkColor ?? "red",
                InkThickness = sharedPdf.InkThickness is >= 1 and <= 24
                    ? sharedPdf.InkThickness
                    : localPdfAnnotations?.InkThickness ?? 3,
            };
        }
        data.Audio = localAudio?.Copy() ?? new AudioSettings();
        if (Has("Audio") && Reshape<AudioSettings>(payload.Audio) is { } sharedAudio)
        {
            data.Audio = sharedAudio;
            if (!string.IsNullOrWhiteSpace(data.Audio.InputFolder)) data.Audio.InputFolder = Resolve(data.Audio.InputFolder, roots);
            if (!string.IsNullOrWhiteSpace(data.Audio.ProcessedFolder)) data.Audio.ProcessedFolder = Resolve(data.Audio.ProcessedFolder, roots);
            data.Audio.WhisperModelFile = ResolveSharedModel(payload.Audio.WhisperModelFile, roots, localAudio?.WhisperModelFile);
            data.Audio.ToolsFolder = "";
        }
        var ocr = Has("Ocr") ? payload.Ocr : null;
        if (ocr is null)
        {
            var local = localOcrSettings ?? new SharedOcrSettings { AutoOnIndex = localOcrEnabled };
            data.OcrEnabled = localOcrEnabled;
            data.OcrSpanish = local.Spanish;
            data.OcrEnglish = local.English;
            data.OcrFrench = local.French;
            data.OcrActive = local.Active is null ? null : MacOcrLanguages.Normalize(local.Active);
            data.OcrMaxPages = local.MaxPages;
            data.OcrRenderWidth = local.RenderWidth;
            data.ScanThickness = local.ScanThickness;
            data.ScanBackground = local.ScanBackground;
            data.ScanRemoveSpecks = local.ScanRemoveSpecks;
        }
        else
        {
            data.OcrEnabled = ocr.AutoOnIndex;
            data.OcrSpanish = ocr.Spanish;
            data.OcrEnglish = ocr.English;
            data.OcrFrench = ocr.French;
            data.OcrActive = ocr.Active is null ? null : MacOcrLanguages.Normalize(ocr.Active);
            data.OcrMaxPages = ocr.MaxPages;
            data.OcrRenderWidth = ocr.RenderWidth;
            data.ScanThickness = ocr.ScanThickness;
            data.ScanBackground = ocr.ScanBackground;
            data.ScanRemoveSpecks = ocr.ScanRemoveSpecks;
        }
        if (MacOcrLanguages.Effective(data.OcrActive, data.OcrSpanish, data.OcrEnglish, data.OcrFrench).Count == 0)
            throw new InvalidDataException("El perfil compartido no tiene ningún idioma de OCR seleccionado.");
        if (data.OcrMaxPages is < 0 or > 100_000 || data.OcrRenderWidth is < 1000 or > 5000 ||
            data.ScanThickness is < 0 or > 2 || data.ScanBackground is < 0 or > 2)
            throw new InvalidDataException("El perfil compartido contiene ajustes de OCR fuera de los límites admitidos.");
        return data;
    }

    public static void Write(string folder, IReadOnlyDictionary<string, string> roots, SharedProfileData data)
        => _ = WriteCore(folder, roots, data, expectedFingerprint: null, requireUnchanged: false, baseline: null, out _);

    public static string WriteIfUnchanged(string folder, IReadOnlyDictionary<string, string> roots, SharedProfileData data,
        string? expectedFingerprint)
    {
        return WriteCore(folder, roots, data, expectedFingerprint, requireUnchanged: true, baseline: null, out _)
            ?? throw new IOException("El archivo compartido desapareció después de guardarse.");
    }

    /// <summary>
    /// Writes only what this Mac changed since <paramref name="baseline"/> (see <see cref="SharedMerge"/>), keeping what other computers saved
    /// meanwhile. Without a baseline (the file was never read here) it falls back to <see cref="WriteIfUnchanged"/>. <paramref name="tookOthers"/> says
    /// whether the file keeps values from another computer that this Mac has not loaded yet.
    /// </summary>
    public static string WriteMerged(string folder, IReadOnlyDictionary<string, string> roots, SharedProfileData data,
        string? expectedFingerprint, JsonObject? baseline, out bool tookOthers)
    {
        return WriteCore(folder, roots, data, expectedFingerprint, requireUnchanged: baseline is null, baseline, out tookOthers)
            ?? throw new IOException("El archivo compartido desapareció después de guardarse.");
    }

    /// <summary>The shared settings of this Mac as they would be published, without the stamp of who saved them and when: the merge baseline.</summary>
    public static JsonObject Snapshot(IReadOnlyDictionary<string, string> roots, SharedProfileData data) =>
        SharedConfigStore.Snapshot(ToSettings(data), new Dictionary<string, string>(roots, StringComparer.OrdinalIgnoreCase));

    private static string? WriteCore(string folder, IReadOnlyDictionary<string, string> roots, SharedProfileData data,
        string? expectedFingerprint, bool requireUnchanged, JsonObject? baseline, out bool tookOthers)
    {
        tookOthers = false;
        var folderError = MacWritableFolderPolicy.ValidateOutput(folder);
        if (folderError is not null) throw new InvalidOperationException("No se puede escribir el perfil compartido: " + folderError);
        Directory.CreateDirectory(folder);
        var file = SharedFile(folder);
        var sourceBytes = MacSharedFileAccess.ReadBytes(file);
        var sourceFingerprint = sourceBytes is null ? null : Fingerprint(sourceBytes);
        EnsureExpectedFingerprint(expectedFingerprint, sourceFingerprint, requireUnchanged);
        var archiveIssue = MacArchiveByDateService.Validate(data.ArchiveFolder,
            string.IsNullOrWhiteSpace(data.ArchiveSubfolder) ? "scraps" : data.ArchiveSubfolder.Trim(),
            data.Bases.Select(definition => definition.BaseRoot));
        if (archiveIssue is not null) throw new InvalidOperationException("La regla de archivo compartida no es válida: " + archiveIssue);

        var result = NewStore().Write(ToSettings(data), AsMachine(folder, roots), baseline);
        tookOthers = result.TookOthers;
        if (!result.Written)
        {
            if (requireUnchanged)
                EnsureExpectedFingerprint(expectedFingerprint, Fingerprint(MacSharedFileAccess.ReadBytes(file)), requireUnchanged: true);
            return sourceFingerprint;
        }
        return Fingerprint(new UTF8Encoding(false).GetBytes(result.Text!));
    }

    private static IEnumerable<IndexDefinition> SharedBases(SharedProfileData data) =>
        data.Bases.Where(definition => !data.LocalBaseRoots.Any(root => PathSemantics.PathsEqual(root, definition.BaseRoot)));

    /// <summary>This Mac's settings in the shared model, with local paths (the store writes them with aliases).</summary>
    private static SharedSettings ToSettings(SharedProfileData data)
    {
        var settings = new SharedSettings
        {
            Bases = SharedBases(data).Select(definition => definition.BaseRoot).ToList(),
            BaseNames = SharedBases(data).Where(definition => !string.IsNullOrWhiteSpace(definition.Name) && definition.Name != BaseNaming.FolderName(definition.BaseRoot))
                .GroupBy(definition => definition.BaseRoot, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase),
            BaseGroups = BaseGrouping.Shared(data.BaseGroups, root => data.LocalBaseRoots.Any(local => PathSemantics.PathsEqual(local, root))),
            CloudManagedBases = SharedBases(data).Where(definition => definition.TreatAsCloudManaged).Select(definition => definition.BaseRoot).ToList(),
            FavoriteFolders = data.FavoriteFolders.ToList(),
            SavedSearches = data.SavedSearches.Select(search => new SavedSearch { Name = search.Name, Query = search.Query, Base = search.Base ?? "", Folder = search.Folder ?? "", Group = search.Group }).ToList(),
            FeedSources = data.Feeds.Select(feed => new FeedSource { Name = feed.Name, Url = feed.Url }).ToList(),
            FeedOldestFirst = data.FeedOldestFirst,
            FeedAutoReadOnNext = data.FeedAutoReadOnNext,
            FeedCustomCss = data.FeedCustomCss,
            FeedProfile = data.FeedProfile,
            FeedPdfFolder = data.FeedPdfDirectory,
            FeedSummaryFolder = data.FeedSummaryDirectory,
            CacheFolder = data.CacheDirectory,
            SuggestFolders = data.SuggestFolders,
            SummaryPrompt = data.SummaryPrompt,
            TranslationPrompt = data.TranslationPrompt,
            Search = Reshape<SearchSettings>(data.Extraction) ?? new SearchSettings(),
            Rules = new RulesSettings
            {
                ArchiveFolder = data.ArchiveFolder,
                ArchiveSubfolder = string.IsNullOrWhiteSpace(data.ArchiveSubfolder) ? "scraps" : data.ArchiveSubfolder.Trim(),
                Items = data.AutoRules.Select(rule => Reshape<AutoRule>(rule)!).ToList(),
            },
            PdfAnnotations = new PdfAnnotationSettings
            {
                HighlightColors = MacPdfHighlightPalette.Normalize(data.PdfAnnotations.HighlightColors),
                HighlightDefault = MacPdfHighlightPalette.ResolveHex(data.PdfAnnotations.HighlightColor, data.PdfAnnotations.HighlightColors),
                TextColor = SharedNoteColor(data.PdfAnnotations.NoteTextColor),
                TextSize = data.PdfAnnotations.NoteFontSize,
                InkColor = data.PdfAnnotations.InkColor,
                InkThickness = data.PdfAnnotations.InkThickness,
            },
            Audio = Reshape<Scrinium.Core.AudioSettings>(data.Audio) ?? new Scrinium.Core.AudioSettings(),
            Ocr = new OcrSettings
            {
                AutoOnIndex = data.OcrEnabled,
                Spanish = data.OcrSpanish,
                English = data.OcrEnglish,
                French = data.OcrFrench,
                Active = MacOcrLanguages.Effective(data.OcrActive, data.OcrSpanish, data.OcrEnglish, data.OcrFrench),
                MaxPages = data.OcrMaxPages,
                RenderWidth = data.OcrRenderWidth,
                ScanThickness = data.ScanThickness,
                ScanBackground = data.ScanBackground,
                ScanRemoveSpecks = data.ScanRemoveSpecks,
            },
        };
        return settings;
    }

    public static string? Fingerprint(string folder)
    {
        var file = SharedFile(folder);
        return Fingerprint(MacSharedFileAccess.ReadBytes(file));
    }

    private static string Fingerprint(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string? Fingerprint(byte[]? bytes) => bytes is null ? null : Fingerprint(bytes.AsSpan());

    private static void EnsureExpectedFingerprint(string? expected, string? actual, bool requireUnchanged)
    {
        if (requireUnchanged && !string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException("scrinium-shared.json cambió desde que se cargó. Se guardó la configuración local; vuelve a abrir Ajustes de sincronización para cargar el perfil nuevo o elige reemplazarlo expresamente.");
    }

    public static string? ValidateRoots(IReadOnlyDictionary<string, string> roots)
    {
        foreach (var (alias, path) in roots)
        {
            if (string.Equals(alias, "Inbox", StringComparison.OrdinalIgnoreCase)) return "Inbox es un alias reservado por ScriniumMac.";
            if (!Regex.IsMatch(alias, "^[A-Za-z0-9_]+$")) return $"El alias «{alias}» solo puede contener letras, números y _ .";
            if (!Path.IsPathRooted(path)) return $"La ruta del alias «{alias}» debe ser absoluta.";
        }
        return null;
    }

    private static string ToPortable(string path, IReadOnlyDictionary<string, string> roots)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var pair in roots.OrderByDescending(pair => pair.Value.Length))
        {
            var root = Path.GetFullPath(pair.Value).TrimEnd(Path.DirectorySeparatorChar);
            if (PathSemantics.PathsEqual(fullPath, root)) return "{" + pair.Key + "}";
            if (PathSemantics.IsWithinRoot(fullPath, root))
                return "{" + pair.Key + "}/" + Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        }
        return fullPath;
    }

    /// <summary>The path as it is written in shared files: {Alias}/sub under an alias, else the full local path.</summary>
    internal static string Portable(string path, IReadOnlyDictionary<string, string> roots) => ToPortable(path, roots);

    internal static string Resolve(string path, IReadOnlyDictionary<string, string> roots)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var match = Regex.Match(path, @"^\{([A-Za-z0-9_]+)\}(?:/(.*))?$");
        if (!match.Success)
        {
            if (Path.IsPathRooted(path)) return Path.GetFullPath(path);
            throw new InvalidDataException($"La ruta compartida «{path}» no usa un alias válido.");
        }
        if (!roots.TryGetValue(match.Groups[1].Value, out var root)) throw new InvalidDataException($"Falta el alias «{match.Groups[1].Value}» en este Mac.");
        var relative = match.Groups[2].Value.Replace('/', Path.DirectorySeparatorChar);
        if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is ".." or ".")) throw new InvalidDataException("El archivo compartido contiene una ruta relativa insegura.");
        var fullRoot = Path.GetFullPath(root);
        var resolved = Path.GetFullPath(Path.Combine(fullRoot, relative));
        if (!PathSemantics.IsWithinRoot(resolved, fullRoot))
            throw new InvalidDataException("Una ruta compartida sale de la carpeta del alias.");
        return resolved;
    }

    private static string ResolveSharedModel(string? sharedModel, IReadOnlyDictionary<string, string> roots, string? localModel)
    {
        if (string.IsNullOrWhiteSpace(sharedModel)) return "ggml-large-v3-turbo.bin";
        var alias = Regex.Match(sharedModel, @"^\{([A-Za-z0-9_]+)\}(?:/(.*))?$");
        if (alias.Success) return Resolve(sharedModel, roots);

        // Earlier profiles could contain an absolute model path. Do not import another Mac's path.
        var portableName = IsAbsolutePathOnAnyPlatform(sharedModel) ? PortableFileName(sharedModel) : sharedModel;
        if (!string.IsNullOrWhiteSpace(localModel) && Path.IsPathRooted(localModel) && !IsUnderAnyAlias(localModel, roots))
            return localModel;
        return portableName;
    }

    private static bool IsAbsolutePathOnAnyPlatform(string path) => Path.IsPathRooted(path) ||
        Regex.IsMatch(path, @"^[A-Za-z]:[\\/]|^\\\\");

    private static string NormalizeSharedNoteColor(string? value)
    {
        var normalized = value?.Trim() ?? "";
        return normalized.ToUpperInvariant() switch
        {
            "BLACK" or "#000000" => "black",
            "BLUE" or "#0000FF" or "#0000FFFF" => "blue",
            "GREEN" or "#008000" or "#008000FF" => "green",
            "RED" or "#FF0000" or "#FF0000FF" => "red",
            _ => MacPdfHighlightPalette.IsHexColor(normalized) ? normalized.ToUpperInvariant() : "system",
        };
    }

    private static string SharedNoteColor(string? value) => value?.ToLowerInvariant() switch
    {
        "black" => "#000000",
        "blue" => "#0000FF",
        "green" => "#008000",
        "red" => "#FF0000",
        _ when MacPdfHighlightPalette.IsHexColor(value) => value!.ToUpperInvariant(),
        _ => "",
    };

    private static string PortableFileName(string path) => path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";

    private static bool IsUnderAnyAlias(string path, IReadOnlyDictionary<string, string> roots)
    {
        var fullPath = Path.GetFullPath(path);
        foreach (var rootPath in roots.Values)
        {
            if (PathSemantics.IsWithinRoot(fullPath, rootPath)) return true;
        }
        return false;
    }

    private static IndexDefinition Clone(IndexDefinition definition) => JsonSerializer.Deserialize<IndexDefinition>(JsonSerializer.Serialize(definition)) ?? new IndexDefinition();
    private static AutoRule Clone(AutoRule rule) => new()
    {
        Name = rule.Name, Enabled = rule.Enabled, AutoRun = rule.AutoRun, Extensions = rule.Extensions,
        NameContains = rule.NameContains, NameRegex = rule.NameRegex, ContentContains = rule.ContentContains,
        MinSizeKb = rule.MinSizeKb, MaxSizeKb = rule.MaxSizeKb, OlderThanDays = rule.OlderThanDays,
        Action = rule.Action, Destination = rule.Destination, RenamePattern = rule.RenamePattern, StopAfter = rule.StopAfter,
    };
}
