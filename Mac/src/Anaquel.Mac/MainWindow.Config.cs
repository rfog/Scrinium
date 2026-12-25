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
    private string GetIndexDirectory(IndexDefinition definition) => Catalog.DirectoryFor(definition);

    /// <summary>
    /// The Inbox in a synced folder (Synology Drive, Dropbox…) is not "cloud managed" as a whole: that would refuse every file, downloaded or not, and
    /// index none of their contents. As the bases and Anaquel for Windows, each file is checked (SkipCloudPlaceholders) and only the real placeholders
    /// are left alone.
    /// </summary>
    private IndexDefinition CreateInboxIndexDefinition()
    {
        var options = _config.InboxIndex;
        return new IndexDefinition
        {
            Name = "Inbox",
            BaseRoot = _inboxDirectory,
            PortableId = "{Inbox}",
            Recursive = options?.Recursive ?? true,
            SkipCloudPlaceholders = true,
            TreatAsCloudManaged = options?.TreatAsCloudManaged ?? false,
            DownloadOnlineFiles = options?.DownloadOnlineFiles ?? false,
            NamesFirst = options?.NamesFirst ?? false,
            VerifyContentHashes = options?.VerifyContentHashes ?? false,
            IncludedFolders = options?.IncludedFolders.ToList() ?? new(),
            Extensions = options?.Extensions.ToList() ?? new(),
        };
    }

    /// <summary>In a known provider's folder; or with options already saved, which must stay reachable if the Inbox is moved out of it.</summary>
    private bool OffersInboxIndexOptions() => _config.InboxIndex is not null || CloudProviderPathPolicy.IsPotentialOnlineOnlyFile(
        Path.Combine(_inboxDirectory, ".scrinium-probe"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private IndexDefinition[] GetSearchIndexDefinitions() =>
        new[] { CreateInboxIndexDefinition() }.Concat(_config.Bases).ToArray();

    private IndexDefinition? SearchDefinitionForCurrentFolder() =>
        _currentDefinition ?? (_currentFolderPath is not null && IsWithinRoot(_currentFolderPath, _inboxDirectory)
            ? CreateInboxIndexDefinition()
            : null);

    private string ResolveIndexDirectory(string? configuredDirectory) => string.IsNullOrWhiteSpace(configuredDirectory)
        ? Path.Combine(_dataDirectory, "Indexes")
        : Path.GetFullPath(configuredDirectory);

    private string ResolveInboxDirectory(string? configuredDirectory)
    {
        if (string.IsNullOrWhiteSpace(configuredDirectory)) return Path.Combine(_dataDirectory, "Inbox");
        try { return Path.GetFullPath(configuredDirectory); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        { return Path.Combine(_dataDirectory, "Inbox"); }
    }

    private MacConfig LoadConfig()
    {
        var loaded = MacConfigStore.ReadOrDefault(_configPath, new MacConfig());
        _configLoadError = loaded.Error;
        if (_configLoadError is null && File.Exists(_configPath))
        {
            try { return ApplyOcrDefaultCompatibility(loaded.Value, File.ReadAllText(_configPath)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _configLoadError = "No se pudo completar la lectura de config.json; no se guardará sobre el perfil automáticamente. Detalle: " + ex.Message;
            }
        }
        return loaded.Value;
    }

    private static MacConfig ApplyOcrDefaultCompatibility(MacConfig config, string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            !document.RootElement.EnumerateObject().Any(property => property.Name.Equals(nameof(MacConfig.OcrEnabled), StringComparison.OrdinalIgnoreCase)))
            config.OcrEnabled = true; // Older ScriniumMac profiles defaulted to automatic OCR; keep that explicit legacy behavior.
        return config;
    }

    private static MacConfig NormalizeConfigShape(MacConfig? config)
    {
        config ??= new MacConfig();
        config.Bases = (config.Bases ?? new()).Where(definition => definition is not null).ToList();
        foreach (var definition in config.InboxIndex is null ? config.Bases : config.Bases.Append(config.InboxIndex))
        {
            definition.Name ??= string.Empty;
            definition.BaseRoot ??= string.Empty;
            definition.PortableId ??= string.Empty;
            definition.IncludedFolders = (definition.IncludedFolders ?? new()).Where(folder => !string.IsNullOrWhiteSpace(folder)).ToList();
            definition.Extensions = (definition.Extensions ?? new()).Where(extension => !string.IsNullOrWhiteSpace(extension)).ToList();
        }
        config.BaseGroups = BaseGrouping.Clean(config.BaseGroups, config.Bases.Select(definition => definition.BaseRoot));
        config.ExpandedGroups ??= new();
        config.Feeds = (config.Feeds ?? new()).Where(feed => feed is not null).ToList();
        foreach (var feed in config.Feeds) { feed.Name ??= string.Empty; feed.Url ??= string.Empty; }
        config.FavoriteFolders = (config.FavoriteFolders ?? new()).Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        config.SavedSearches = (config.SavedSearches ?? new()).Where(search => search is not null).ToList();
        foreach (var search in config.SavedSearches) { search.Name ??= string.Empty; search.Query ??= string.Empty; }
        config.RecentFolders = (config.RecentFolders ?? new()).Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        config.PendingMoves = (config.PendingMoves ?? new()).Where(move => move is not null).ToList();
        foreach (var move in config.PendingMoves) { move.Source ??= string.Empty; move.Destination ??= string.Empty; }
        config.ViewMode = config.ViewMode == "icons" ? "icons" : "list"; // icons came back with the thumbnails of PDF and ePub (0.8.1)
        config.ListColumnWidths ??= string.Empty;
        config.AiProviderModels ??= new(StringComparer.OrdinalIgnoreCase);
        config.AiTaskModels ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var key in config.AiProviderModels.Keys.ToArray())
            config.AiProviderModels[key] ??= key.Equals(LlmClientFactory.Gemini, StringComparison.OrdinalIgnoreCase) ? "gemini-3.5-flash-lite" :
                key.Equals(LlmClientFactory.Claude, StringComparison.OrdinalIgnoreCase) ? "claude-sonnet-5" : string.Empty;
        foreach (var key in config.AiTaskModels.Keys.ToArray()) config.AiTaskModels[key] ??= string.Empty;
        config.AiProviderModels.TryAdd(LlmClientFactory.LmStudio, string.Empty);
        config.AiProviderModels.TryAdd(LlmClientFactory.Gemini, "gemini-3.5-flash-lite");
        config.AiProviderModels.TryAdd(LlmClientFactory.Claude, "claude-sonnet-5");
        config.AiLocalModels = (config.AiLocalModels ?? new()).Where(model => !string.IsNullOrWhiteSpace(model)).ToList();
        config.AiExtraModels = (config.AiExtraModels ?? new()).Where(model => !string.IsNullOrWhiteSpace(model)).ToList();
        config.AiProvider ??= LlmClientFactory.LmStudio;
        config.AiEndpoint ??= "http://localhost:1234";
        config.AiModel ??= string.Empty;
        config.AiLanguage ??= "español";
        config.AiSummaryPrompt ??= FeedSummaryPrompt.Default;
        config.AiTranslationPrompt = FeedTranslationPrompt.Custom(config.AiTranslationPrompt) ?? FeedTranslationPrompt.Default; // an old default gives way to the new one
        config.FeedCustomCss ??= string.Empty;
        config.FeedProfile ??= "A4";
        config.FeedPdfDirectory ??= string.Empty;
        config.FeedSummaryDirectory ??= string.Empty;
        config.CacheDirectory ??= string.Empty;
        config.IndexDirectory ??= string.Empty;
        config.InboxDirectory ??= string.Empty;
        config.WatchFolder ??= string.Empty;
        config.ArchiveFolder ??= string.Empty;
        config.ArchiveSubfolder ??= "scraps";
        config.Extraction ??= new ExtractionSettings();
        config.Extraction.ExtraTextExtensions ??= string.Empty;
        config.Audio ??= new AudioSettings();
        config.Audio.InputFolder ??= string.Empty;
        config.Audio.ProcessedFolder ??= string.Empty;
        config.Audio.ToolsFolder ??= string.Empty;
        config.Audio.Language ??= "es";
        config.Audio.WhisperModelFile ??= "ggml-large-v3-turbo.bin";
        config.Audio.SummaryPrompt ??= string.Empty;
        config.PdfAnnotations ??= new MacPdfAnnotationSettings();
        config.Theme = MacThemeSettingsService.Normalize(config.Theme);
        config.TranslatorAppPath ??= string.Empty;
        config.AutoRules = (config.AutoRules ?? new()).Where(rule => rule is not null).ToList();
        foreach (var rule in config.AutoRules) NormalizeAutoRuleText(rule);
        return config;

        static void NormalizeAutoRuleText(AutoRule rule)
        {
            rule.Name ??= "Nueva regla"; rule.Extensions ??= string.Empty; rule.NameContains ??= string.Empty;
            rule.NameRegex ??= string.Empty; rule.ContentContains ??= string.Empty; rule.Action ??= "Move";
            rule.Destination ??= string.Empty; rule.RenamePattern ??= string.Empty;
        }
    }
}
