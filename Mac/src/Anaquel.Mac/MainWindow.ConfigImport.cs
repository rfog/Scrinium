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
    private async Task ExportConfigurationAsync()
    {
        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar configuración de AnaquelMac",
            SuggestedFileName = "anaquel-mac-profile.json",
            DefaultExtension = "json",
            FileTypeChoices = new[] { new FilePickerFileType("Configuración JSON") { Patterns = new[] { "*.json" } } },
        });
        if (file is null) return;
        try
        {
            var snapshot = JsonSerializer.SerializeToUtf8Bytes(_config, JsonOptions);
            await using var output = await file.OpenWriteAsync();
            await output.WriteAsync(snapshot);
            _status.Text = $"Configuración exportada: {file.Name}. Las claves de IA no se incluyen; permanecen en el Llavero de este Mac.";
        }
        catch (Exception ex) { _status.Text = "No se pudo exportar la configuración: " + ex.Message; }
    }

    private async Task ImportConfigurationAsync()
    {
        var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar configuración de Anaquel o AnaquelMac",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Configuración JSON") { Patterns = new[] { "*.json" } } },
        });
        if (selected.Count == 0) return;
        using var selectedFile = selected[0];
        try
        {
            await using var input = await selectedFile.OpenReadAsync();
            using var buffer = new MemoryStream();
            var chunk = new byte[32 * 1024];
            int read;
            while ((read = await input.ReadAsync(chunk)) > 0)
            {
                if (buffer.Length + read > 10 * 1024 * 1024) throw new InvalidDataException("El archivo de configuración supera 10 MB.");
                await buffer.WriteAsync(chunk.AsMemory(0, read));
            }
            buffer.Position = 0;
            var json = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
            var parsedCandidate = ParseImportedConfiguration(json)
                ?? throw new InvalidDataException("El archivo no contiene una configuración válida.");
            var candidate = NormalizeConfigShape(parsedCandidate);
            PreserveCurrentBasesWhenLegacyHasNoUsablePaths(candidate, _config, IsAnaquelWpfConfiguration(json));
            var validationError = ValidateImportedConfig(candidate, _dataDirectory, _inboxDirectory, _machineSettings.Roots);
            if (validationError is not null) throw new InvalidDataException(validationError);
            candidate.InboxDirectory = _config.InboxDirectory;
            candidate.WatchFolder = _config.WatchFolder;
            var importedInboxError = InboxStorageService.Validate(_inboxDirectory, Path.Combine(_dataDirectory, "Inbox"),
                _dataDirectory, ResolveIndexDirectory(_config.IndexDirectory), candidate.Bases.Select(definition => definition.BaseRoot),
                candidate.WatchFolder, _machineSettings.SharedFolder);
            if (importedInboxError is not null) throw new InvalidDataException("La configuración importada entra en conflicto con el Inbox local: " + importedInboxError);
            var watchImportError = MacInboxFolderWatcher.Validate(candidate.WatchFolder, _inboxDirectory, _dataDirectory,
                ResolveIndexDirectory(_config.IndexDirectory), candidate.Bases.Select(definition => definition.BaseRoot));
            if (watchImportError is not null) throw new InvalidDataException("La carpeta vigilada actual entra en conflicto con las bases importadas: " + watchImportError);
            var importedCloudPermissions = candidate.Bases.Count(IndexSettingsDialog.IsDownloadCloudEnabled);
            var importConfirmation = new ConfigurationImportConfirmationDialog(candidate.Bases.Count, candidate.Feeds.Count,
                candidate.AutoRules.Count, candidate.ImportedStartAtLogin, CanImportStartAtLogin,
                importedCloudPermissions);
            if (await importConfirmation.ShowDialog<bool>(this) != true) return;

            CloudImportSettingsPolicy.Apply(candidate.Bases, _config.Bases, importConfirmation.ApplyImportedCloudDownloadPermissions);

            var importedHotKeys = new[]
            {
                candidate.ImportedToggleWindowHotKey, candidate.ImportedQuickCaptureHotKey, candidate.ImportedScreenshotHotKey,
            };

            candidate.PendingMoves.Clear();
            candidate.FavoriteFolders = candidate.FavoriteFolders
                .Where(path => IsAllowedFolder(path, candidate.Bases, _inboxDirectory)).Distinct(PathComparer()).ToList();
            candidate.RecentFolders = candidate.RecentFolders
                .Where(path => IsAllowedFolder(path, candidate.Bases, _inboxDirectory)).Distinct(PathComparer()).Take(8).ToList();
            // A group whose folders are of another computer would come in empty
            candidate.BaseGroups = BaseGrouping.Clean(candidate.BaseGroups, candidate.Bases.Select(definition => definition.BaseRoot)).Where(group => group.Bases.Count > 0).ToList();
            candidate.SavedSearches = FilterImportedSavedSearches(candidate.SavedSearches, candidate.Bases, _inboxDirectory);

            var previous = _config;
            var previousLoadError = _configLoadError;
            candidate.IndexDirectory = previous.IndexDirectory;
            candidate.InboxDirectory = previous.InboxDirectory;
            candidate.InboxIndex = previous.InboxIndex;
            candidate.WatchFolder = previous.WatchFolder;
            candidate.WindowWidth = previous.WindowWidth;
            candidate.WindowHeight = previous.WindowHeight;
            candidate.WindowX = previous.WindowX;
            candidate.WindowY = previous.WindowY;
            candidate.TreePaneWidth = previous.TreePaneWidth;
            candidate.ListPaneWidth = previous.ListPaneWidth;
            candidate.WindowMaximized = previous.WindowMaximized;
            _config = candidate;
            _configLoadError = null;
            try { SaveConfig(); }
            catch
            {
                _config = previous;
                _configLoadError = previousLoadError;
                throw;
            }
            Topmost = _config.AlwaysOnTop;
            MacThemeSettingsService.Apply(_config.Theme);
            _indexDirectory = ResolveIndexDirectory(_config.IndexDirectory);
            Directory.CreateDirectory(_indexDirectory);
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
            ConfigureInboxFolderWatcher();
            ConfigureInboxRuleWatcher();
            RefreshTree();
            var machineWarning = ApplyImportedMachineHotKeys(importedHotKeys);
            string? startupWarning = null;
            if (importConfirmation.ApplyImportedStartAtLogin && candidate.ImportedStartAtLogin is { } importedStartAtLogin)
                startupWarning = await ApplyImportedStartAtLoginAsync(importedStartAtLogin);
            _status.Text = _sharedWriteFailed
                ? "Configuración importada localmente, pero no se pudo actualizar la copia compartida: " + _sharedProfileStatus
                : $"Configuración importada: {_config.Bases.Count} base(s), {_config.Feeds.Count} feed(s). Las claves del Llavero y el estado de lectura local se conservaron.";
            if (machineWarning is not null) _status.Text += " " + machineWarning;
            if (startupWarning is not null) _status.Text += " " + startupWarning;
        }
        catch (Exception ex) { _status.Text = "No se pudo importar la configuración: " + ex.Message; }
    }

    private static MacConfig? ParseImportedConfiguration(string json)
    {
        var document = JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidDataException("El archivo de configuración debe contener un objeto JSON.");
        var legacyAi = document["Ai"] as JsonObject;
        var bases = document["Bases"] as JsonArray;
        string? importedToggleHotKey = null;
        string? importedCaptureHotKey = null;
        string? importedScreenshotHotKey = null;
        bool? importedStartAtLogin = null;
        var isAnaquelConfig = IsAnaquelWpfConfiguration(document);
        if (isAnaquelConfig)
        {
            static string? Text(JsonNode? node) { try { return node?.GetValue<string>(); } catch (InvalidOperationException) { return null; } }
            static bool Flag(JsonNode? node, bool fallback) { try { return node?.GetValue<bool>() ?? fallback; } catch (InvalidOperationException) { return fallback; } }
            static int Number(JsonNode? node, int fallback) { try { return node?.GetValue<int>() ?? fallback; } catch (InvalidOperationException) { return fallback; } }
            static double Decimal(JsonNode? node, double fallback) { try { return node?.GetValue<double>() ?? fallback; } catch (InvalidOperationException) { return fallback; } }
            static string? MaterialColor(JsonNode? node)
            {
                var name = Text(node);
                if (name is null) return null;
                return name switch
                {
                    "Red" => "#F44336", "Pink" => "#E91E63", "Purple" => "#9C27B0", "DeepPurple" => "#673AB7",
                    "Indigo" => "#3F51B5", "Blue" => "#2196F3", "LightBlue" => "#03A9F4", "Cyan" => "#00BCD4",
                    "Teal" => "#009688", "Green" => "#4CAF50", "LightGreen" => "#8BC34A", "Lime" => "#CDDC39",
                    "Yellow" => "#FFEB3B", "Amber" => "#FFC107", "Orange" => "#FF9800", "DeepOrange" => "#FF5722",
                    "Brown" => "#795548", "BlueGrey" => "#607D8B", "Grey" => "#9E9E9E",
                    _ => name,
                };
            }
            static string LegacyShortcut(JsonNode? node, string fallback)
            {
                if (node is not JsonObject chord) return fallback;
                var key = Text(chord["Key"]);
                var modifiers = Text(chord["Modifiers"]);
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(modifiers) || !modifiers.Contains("Control", StringComparison.OrdinalIgnoreCase) ||
                    !modifiers.Contains("Shift", StringComparison.OrdinalIgnoreCase)) return fallback;
                if (new[] { "F", "N", "A", "I" }.Contains(key, StringComparer.OrdinalIgnoreCase)) return fallback;
                var gesture = $"Meta+Shift+{key}";
                try { _ = KeyGesture.Parse(gesture); return gesture; }
                catch { return fallback; }
            }
            static string LegacyGlobalHotKey(JsonNode? node, string fallback)
            {
                if (node is not JsonObject chord) return fallback;
                var key = Text(chord["Key"]);
                var modifiers = Text(chord["Modifiers"]);
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(modifiers)) return fallback;
                var parts = modifiers.Split(new[] { ',', '+', ' ' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (!parts.Contains("Control", StringComparer.OrdinalIgnoreCase) || !parts.Contains("Alt", StringComparer.OrdinalIgnoreCase)) return fallback;
                var gesture = "Control+Option+" + (parts.Contains("Shift", StringComparer.OrdinalIgnoreCase) ? "Shift+" : "") + key;
                return MacGlobalHotKeyService.TryParseChord(gesture, out _, out _) ? gesture : fallback;
            }

            if (document["Bases"] is JsonArray legacyBases)
            {
                var migratedBases = new JsonArray();
                foreach (var entry in legacyBases)
                {
                    if (entry is JsonValue value && value.TryGetValue<string>(out var path) && !string.IsNullOrWhiteSpace(path) &&
                        Path.IsPathRooted(path) && Directory.Exists(path))
                    {
                        var root = Path.TrimEndingDirectorySeparator(path);
                        migratedBases.Add(new JsonObject
                        {
                            ["Name"] = Path.GetFileName(root),
                            ["BaseRoot"] = root,
                            ["Recursive"] = true,
                            ["SkipCloudPlaceholders"] = true,
                        });
                    }
                }
                document["Bases"] = migratedBases;
            }

            if (legacyAi is not null)
            {
                var lmStudioModel = Text(legacyAi["LmStudioModel"]) ?? "";
                var geminiModel = Text(legacyAi["GeminiModel"]) ?? "gemini-3.5-flash-lite";
                var claudeModel = Text(legacyAi["ClaudeModel"]) ?? "claude-sonnet-5";
                document["AiProvider"] = Text(legacyAi["Provider"]) ?? LlmClientFactory.LmStudio;
                document["AiEndpoint"] = Text(legacyAi["LmStudioUrl"]) ?? "http://localhost:1234";
                var provider = Text(legacyAi["Provider"]);
                document["AiModel"] = provider switch
                {
                    LlmClientFactory.Gemini => geminiModel,
                    LlmClientFactory.Claude => claudeModel,
                    _ => lmStudioModel,
                };
                document["AiTaskModels"] = legacyAi["TaskModels"]?.DeepClone() ?? new JsonObject();
                document["AiProviderModels"] = new JsonObject
                {
                    [LlmClientFactory.LmStudio] = lmStudioModel,
                    [LlmClientFactory.Gemini] = geminiModel,
                    [LlmClientFactory.Claude] = claudeModel,
                };
                document["AiLocalModels"] = legacyAi["LocalModels"]?.DeepClone() ?? new JsonArray();
                document["AiExtraModels"] = legacyAi["ExtraModels"]?.DeepClone() ?? new JsonArray();
                document["AiTemperature"] = Decimal(legacyAi["Temperature"], 0.4);
                document["LmStudioNativeApi"] = Flag(legacyAi["LmStudioNativeApi"], true);
                document["AskBeforeFallback"] = Flag(legacyAi["AskBeforeFallback"], true);
                if (legacyAi["LmStudioProfiles"] is JsonArray legacyProfiles) document["LmStudioProfiles"] = legacyProfiles.DeepClone();
                document["AiLanguage"] = Text(legacyAi["Language"]) ?? "español";
            }
            if (document["Theme"] is JsonObject legacyTheme)
            {
                foreach (var key in new[] { "Primary", "Secondary" })
                    if (legacyTheme[key] is not null) legacyTheme[key] = MaterialColor(legacyTheme[key]);
            }
            if (document["Window"] is JsonObject legacyWindow)
            {
                document["WindowWidth"] = Decimal(legacyWindow["Width"], 1280);
                document["WindowHeight"] = Decimal(legacyWindow["Height"], 800);
                document["WindowMaximized"] = Flag(legacyWindow["Maximized"], false);
            }
            // Anaquel WPF stores pane sizes, layout, list mode, sort, and column
            // widths at the config root. Only the outer window frame lives in
            // WindowSettings; retain the nested fallbacks for early Mac imports.
            var legacyWindowSettings = document["Window"] as JsonObject;
            document["TreePaneWidth"] = Decimal(document["TreeWidth"] ?? legacyWindowSettings?["TreeWidth"], 250);
            document["ListPaneWidth"] = Decimal(document["ListWidth"] ?? legacyWindowSettings?["ListWidth"], 330);
            document["ListPaneHeight"] = Decimal(document["ListHeight"] ?? legacyWindowSettings?["ListHeight"], 320);
            document["VerticalLayout"] = Flag(document["VerticalLayout"] ?? legacyWindowSettings?["VerticalLayout"], false);
            var legacyView = Text(document["ViewMode"] ?? legacyWindowSettings?["ViewMode"]);
            document["ViewMode"] = string.Equals(legacyView, "icons", StringComparison.OrdinalIgnoreCase) ? "icons" : "list";
            var sortParts = (Text(document["Sort"] ?? legacyWindowSettings?["Sort"]) ?? "").Split(':');
            if (sortParts.Length == 2 && Enum.TryParse<FileSortKey>(sortParts[0], true, out var legacySort) && Enum.IsDefined(legacySort))
            {
                document["SortKey"] = (int)legacySort;
                document["SortDescending"] = string.Equals(sortParts[1], "desc", StringComparison.OrdinalIgnoreCase);
            }
            if (document["ShortcutKeys"] is JsonObject legacyShortcuts)
            {
                document["ShortcutMove"] = LegacyShortcut(legacyShortcuts["Move"], "Meta+Shift+M");
                document["ShortcutCopy"] = LegacyShortcut(legacyShortcuts["Copy"], "Meta+Shift+C");
                document["ShortcutGo"] = LegacyShortcut(legacyShortcuts["Go"], "Meta+Shift+G");
                document["ShortcutUndo"] = LegacyShortcut(legacyShortcuts["Undo"], "Meta+Shift+Z");
            }
            if (document["GlobalHotkey"] is not null) importedToggleHotKey = LegacyGlobalHotKey(document["GlobalHotkey"], "Control+Option+W");
            if (document["CaptureHotkey"] is not null) importedCaptureHotKey = LegacyGlobalHotKey(document["CaptureHotkey"], "Control+Option+N");
            if (document["ScreenshotHotkey"] is not null) importedScreenshotHotKey = LegacyGlobalHotKey(document["ScreenshotHotkey"], "Control+Option+P");
            if (document["StartWithWindows"] is JsonValue startupNode && startupNode.TryGetValue<bool>(out var startWithWindows))
                importedStartAtLogin = startWithWindows;
            if (document["Search"] is JsonObject searchSettings) document["Extraction"] = searchSettings.DeepClone();
            if (document["Rules"] is JsonObject legacyRules)
            {
                document["ArchiveFolder"] = ExistingFolder(Text(legacyRules["ArchiveFolder"]));
                document["ArchiveSubfolder"] = Text(legacyRules["ArchiveSubfolder"]) ?? "scraps";
                if (legacyRules["Items"] is JsonArray autoRules) document["AutoRules"] = autoRules.DeepClone();
            }
            if (document["Ocr"] is JsonObject ocr)
            {
                document["OcrEnabled"] = Flag(ocr["AutoOnIndex"], false);
                document["OcrSpanish"] = Flag(ocr["Spanish"], true);
                document["OcrEnglish"] = Flag(ocr["English"], true);
                document["OcrFrench"] = Flag(ocr["French"], true);
                if (ocr["Active"] is JsonArray active)
                    document["OcrActive"] = new JsonArray(MacOcrLanguages.Normalize(active.Select(value => value?.ToString() ?? ""))
                        .Select(key => (JsonNode?)JsonValue.Create(key)).ToArray());
                document["OcrMaxPages"] = Number(ocr["MaxPages"], 0);
                document["OcrRenderWidth"] = Number(ocr["RenderWidth"], 2000);
                document["ScanThickness"] = Number(ocr["ScanThickness"], 1);
                document["ScanBackground"] = Number(ocr["ScanBackground"], 1);
                document["ScanRemoveSpecks"] = Flag(ocr["ScanRemoveSpecks"], true);
            }
            if (document["PdfAnnotations"] is JsonObject pdf)
            {
                var highlightDefault = Text(pdf["HighlightDefault"]);
                var legacyPalette = pdf["HighlightColors"] as JsonObject;
                var highlightColors = MacPdfHighlightPalette.Normalize(legacyPalette?.Select(pair =>
                    new KeyValuePair<string, string>(pair.Key, Text(pair.Value) ?? "")));
                var highlightKey = MacPdfHighlightPalette.SelectKey(highlightDefault, highlightColors);
                var textColor = Text(pdf["TextColor"]);
                var resolvedTextColor = textColor;
                if (!string.IsNullOrWhiteSpace(textColor) && textColor.StartsWith('#') &&
                    !MacPdfHighlightPalette.IsHexColor(textColor) && legacyPalette is not null)
                    resolvedTextColor = legacyPalette.FirstOrDefault(pair => string.Equals(Text(pair.Value), textColor, StringComparison.OrdinalIgnoreCase)).Key;
                if (!MacPdfAnnotationSettingsDialog.NoteColors.Contains(resolvedTextColor ?? "system", StringComparer.OrdinalIgnoreCase) &&
                    !MacPdfHighlightPalette.IsHexColor(resolvedTextColor)) resolvedTextColor = "system";
                var inkColor = Text(pdf["InkColor"]);
                if (!MacPdfAnnotationSettingsDialog.InkColors.Contains(inkColor ?? "", StringComparer.OrdinalIgnoreCase) &&
                    !MacPdfHighlightPalette.IsHexColor(inkColor)) inkColor = "red";
                var inkThickness = Number(pdf["InkThickness"], 3);
                if (inkThickness is < 1 or > 24) inkThickness = 3;
                document["PdfAnnotations"] = new JsonObject
                {
                    ["HighlightColor"] = highlightKey,
                    ["HighlightColors"] = JsonSerializer.SerializeToNode(highlightColors, JsonOptions),
                    ["NoteTextColor"] = string.IsNullOrWhiteSpace(resolvedTextColor) ? "system" : resolvedTextColor,
                    ["NoteFontSize"] = Number(pdf["TextSize"], 13) is var size && size > 0 ? size : 13,
                    ["InkColor"] = inkColor,
                    ["InkThickness"] = inkThickness,
                };
            }
            if (document["FeedSources"] is JsonArray feedSources) document["Feeds"] = feedSources.DeepClone();
            static string ExistingFolder(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) && Directory.Exists(path) ? path : "";
            if (document["Audio"] is JsonObject audio)
            {
                foreach (var folderKey in new[] { "InputFolder", "ProcessedFolder", "ToolsFolder" })
                    if (audio[folderKey] is not null) audio[folderKey] = ExistingFolder(Text(audio[folderKey]));
                if (Text(audio["WhisperModelFile"]) is { } model && (Path.IsPathRooted(model) || model.Contains('\\')) && !File.Exists(model))
                    audio["WhisperModelFile"] = model.Split('/', '\\').LastOrDefault() ?? "ggml-large-v3-turbo.bin";
            }
            if (document["FeedPdfFolder"] is not null) document["FeedPdfDirectory"] = ExistingFolder(Text(document["FeedPdfFolder"]));
            if (document["FeedSummaryFolder"] is not null) document["FeedSummaryDirectory"] = ExistingFolder(Text(document["FeedSummaryFolder"]));
            if (document["CacheFolder"] is not null) document["CacheDirectory"] = ExistingFolder(Text(document["CacheFolder"]));
            if (document["IndexFolder"] is not null) document["IndexDirectory"] = ExistingFolder(Text(document["IndexFolder"]));
            if (document["SummaryPrompt"] is not null) document["AiSummaryPrompt"] = Text(document["SummaryPrompt"]) ?? "";
            if (document["TranslationPrompt"] is not null) document["AiTranslationPrompt"] = Text(document["TranslationPrompt"]) ?? "";
            if (document["TranslatorAppPath"] is not null && !MacAppBundleService.IsAppBundle(Text(document["TranslatorAppPath"])))
                document["TranslatorAppPath"] = "";
            if (document["SavedSearches"] is JsonArray savedSearches)
            {
                foreach (var savedSearch in savedSearches.OfType<JsonObject>())
                {
                    if (savedSearch["Base"] is not null) savedSearch["BaseRoot"] = savedSearch["Base"]!.DeepClone();
                    if (savedSearch["Folder"] is not null) savedSearch["FolderPath"] = savedSearch["Folder"]!.DeepClone();
                }
            }
            foreach (var key in new[] { "Ai", "Search", "Ocr", "Rules", "Window", "ShortcutKeys", "PdfAnnotations", "FeedSources", "InboxFolder", "IndexFolder", "CacheFolder", "FeedPdfFolder", "FeedSummaryFolder", "SummaryPrompt", "TranslationPrompt", "StartWithWindows", "GlobalHotkey", "CaptureHotkey", "ScreenshotHotkey", "TrayHintShown" })
                if (key is "PdfAnnotations") continue;
                else if (key is "SummaryPrompt" or "TranslationPrompt" or "IndexFolder" or "CacheFolder" or "FeedPdfFolder" or "FeedSummaryFolder") continue;
                else document.Remove(key);
        }
        var candidate = JsonSerializer.Deserialize<MacConfig>(document.ToJsonString(), JsonOptions);
        if (candidate is not null)
        {
            NormalizeShortcutSettings(candidate);
            candidate.ImportedToggleWindowHotKey = importedToggleHotKey;
            candidate.ImportedQuickCaptureHotKey = importedCaptureHotKey;
            candidate.ImportedScreenshotHotKey = importedScreenshotHotKey;
            candidate.ImportedStartAtLogin = importedStartAtLogin;
        }
        return candidate;
    }

    private string? ApplyImportedMachineHotKeys(string?[] imported)
    {
        if (imported.All(string.IsNullOrWhiteSpace)) return null;
        var previous = (_machineSettings.ToggleWindowHotKey, _machineSettings.QuickCaptureHotKey, _machineSettings.ScreenshotHotKey, _machineSettings.OpenFinderHotKey);
        if (!string.IsNullOrWhiteSpace(imported.ElementAtOrDefault(0))) _machineSettings.ToggleWindowHotKey = imported[0]!;
        if (!string.IsNullOrWhiteSpace(imported.ElementAtOrDefault(1))) _machineSettings.QuickCaptureHotKey = imported[1]!;
        if (!string.IsNullOrWhiteSpace(imported.ElementAtOrDefault(2))) _machineSettings.ScreenshotHotKey = imported[2]!;
        try
        {
            SharedProfileService.SaveMachine(_dataDirectory, _machineSettings);
            _globalHotKeys?.Dispose();
            _globalHotKeys = new MacGlobalHotKeyService(HandleGlobalHotKey,
                _machineSettings.ToggleWindowHotKey, _machineSettings.QuickCaptureHotKey, _machineSettings.ScreenshotHotKey, _machineSettings.OpenFinderHotKey);
            return _globalHotKeys.RegistrationErrors.Count == 0
                ? null
                : "Los atajos globales se guardaron, pero macOS no pudo registrar todos: " + string.Join(" ", _globalHotKeys.RegistrationErrors);
        }
        catch (Exception ex)
        {
            _machineSettings.ToggleWindowHotKey = previous.ToggleWindowHotKey;
            _machineSettings.QuickCaptureHotKey = previous.QuickCaptureHotKey;
            _machineSettings.ScreenshotHotKey = previous.ScreenshotHotKey;
            _globalHotKeys?.Dispose();
            _globalHotKeys = new MacGlobalHotKeyService(HandleGlobalHotKey,
                _machineSettings.ToggleWindowHotKey, _machineSettings.QuickCaptureHotKey, _machineSettings.ScreenshotHotKey, _machineSettings.OpenFinderHotKey);
            return "No se pudieron guardar los atajos importados de Anaquel: " + ex.Message;
        }
    }

    private bool CanImportStartAtLogin => MacLaunchAtLoginService.CanConfigure(OperatingSystem.IsMacOS(),
        Environment.GetEnvironmentVariable("ANAQUEL_MAC_DATA_DIR"), AppContext.BaseDirectory, Environment.ProcessPath);

    private async Task<string?> ApplyImportedStartAtLoginAsync(bool enabled)
    {
        if (!CanImportStartAtLogin) return "No se cambió el inicio de sesión automático porque Anaquel no se está ejecutando desde el bundle normal del Mac.";
        var previous = _machineSettings.StartAtLogin;
        if (previous == enabled) return null;
        var executable = Environment.ProcessPath ?? "";
        try
        {
            await MacLaunchAtLoginService.ApplyAsync(enabled, executable, AppContext.BaseDirectory, _dataDirectory);
            _machineSettings.StartAtLogin = enabled;
            SharedProfileService.SaveMachine(_dataDirectory, _machineSettings);
            return null;
        }
        catch (Exception ex)
        {
            _machineSettings.StartAtLogin = previous;
            string? rollbackError = null;
            try
            {
                await MacLaunchAtLoginService.ApplyAsync(previous, executable, AppContext.BaseDirectory, _dataDirectory);
                SharedProfileService.SaveMachine(_dataDirectory, _machineSettings);
            }
            catch (Exception rollback) { rollbackError = rollback.Message; }
            return "No se pudo aplicar la preferencia de inicio de sesión importada: " + ex.Message +
                   (rollbackError is null ? " Se intentó restaurar la preferencia anterior." : " También falló la restauración: " + rollbackError);
        }
    }

    private static void NormalizeShortcutSettings(MacConfig config)
    {
        var defaults = new[] { "Meta+Shift+M", "Meta+Shift+C", "Meta+Shift+G", "Meta+Shift+Z" };
        var values = new[] { config.ShortcutMove, config.ShortcutCopy, config.ShortcutGo, config.ShortcutUndo };
        try
        {
            var gestures = values.Select(KeyGesture.Parse).ToArray();
            var reserved = gestures.Any(gesture => !gesture.KeyModifiers.HasFlag(KeyModifiers.Meta) || !gesture.KeyModifiers.HasFlag(KeyModifiers.Shift) ||
                ((gesture.Key is Key.F or Key.N or Key.A or Key.I) && gesture.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift)));
            var duplicate = gestures.Select(gesture => $"{gesture.Key}:{gesture.KeyModifiers}").Distinct(StringComparer.Ordinal).Count() != gestures.Length;
            if (!reserved && !duplicate) return;
        }
        catch { }
        config.ShortcutMove = defaults[0]; config.ShortcutCopy = defaults[1]; config.ShortcutGo = defaults[2]; config.ShortcutUndo = defaults[3];
    }

    private static bool IsAnaquelWpfConfiguration(string json)
    {
        return JsonNode.Parse(json) is JsonObject root && IsAnaquelWpfConfiguration(root);
    }

    private static bool IsAnaquelWpfConfiguration(JsonObject root)
    {
        static bool IsWindowsPath(JsonNode? node)
        {
            try
            {
                var path = node?.GetValue<string>();
                return path is not null &&
                       (path.StartsWith("\\\\", StringComparison.Ordinal) ||
                        path.Length >= 3 &&
                        ((path[0] is >= 'A' and <= 'Z') || (path[0] is >= 'a' and <= 'z')) &&
                        path[1] == ':' && path[2] is '\\' or '/');
            }
            catch (InvalidOperationException) { return false; }
        }

        var wpfOnlyThemeColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Red", "Pink", "DeepPurple", "Indigo", "LightBlue", "Cyan", "LightGreen", "Lime",
            "Yellow", "Amber", "DeepOrange", "Brown", "BlueGrey", "Grey",
        };
        var legacySearchPaths = (root["SavedSearches"] as JsonArray)?.OfType<JsonObject>()
            .Any(search => search.ContainsKey("Base") || search.ContainsKey("Folder")) == true;
        var legacyPdfShape = root["PdfAnnotations"] is JsonObject legacyPdf &&
            (legacyPdf.ContainsKey("HighlightDefault") || legacyPdf.ContainsKey("TextSize") || legacyPdf.ContainsKey("TextColor"));
        var legacyThemeColors = (root["Theme"] as JsonObject)?.Any(pair =>
            pair.Value is JsonValue colorValue && colorValue.TryGetValue<string>(out var color) && wpfOnlyThemeColors.Contains(color)) == true;
        var legacyAudioPaths = root["Audio"] is JsonObject legacyAudio &&
            new[] { "InputFolder", "ProcessedFolder", "ToolsFolder", "WhisperModelFile" }
                .Any(key => IsWindowsPath(legacyAudio[key]));
        return root["Ai"] is JsonObject ||
               new[] { "Search", "Ocr", "Rules", "ShortcutKeys", "FeedSources", "InboxFolder", "IndexFolder",
                   "FeedPdfFolder", "FeedSummaryFolder", "CacheFolder", "GlobalHotkey", "CaptureHotkey",
                   "ScreenshotHotkey", "StartWithWindows", "TrayHintShown" }.Any(root.ContainsKey) ||
               root["Bases"] is JsonArray bases && bases.OfType<JsonValue>().Any(value => value.TryGetValue<string>(out _)) ||
               legacySearchPaths || legacyPdfShape || legacyThemeColors || legacyAudioPaths;
    }

    private static void PreserveCurrentBasesWhenLegacyHasNoUsablePaths(MacConfig candidate, MacConfig current, bool isLegacy)
    {
        if (!isLegacy || candidate.Bases.Count != 0) return;
        candidate.Bases = current.Bases.Select(definition => new IndexDefinition
        {
            Name = definition.Name, BaseRoot = definition.BaseRoot, PortableId = definition.PortableId,
            IncludedFolders = definition.IncludedFolders?.ToList() ?? new List<string>(),
            Extensions = definition.Extensions?.ToList() ?? new List<string>(), Recursive = definition.Recursive,
            SkipCloudPlaceholders = definition.SkipCloudPlaceholders, TreatAsCloudManaged = definition.TreatAsCloudManaged,
            DownloadOnlineFiles = definition.DownloadOnlineFiles, NamesFirst = definition.NamesFirst,
            VerifyContentHashes = definition.VerifyContentHashes,
        }).ToList();
    }

    private static string? ValidateImportedConfig(MacConfig candidate, string dataDirectory, string inboxDirectory,
        IReadOnlyDictionary<string, string> machineRoots)
    {
        candidate.Bases ??= new List<IndexDefinition>();
        candidate.Feeds ??= new List<FeedSource>();
        candidate.ExpandedGroups ??= new List<string>();
        candidate.FavoriteFolders ??= new List<string>();
        candidate.SavedSearches ??= new List<SavedSearch>();
        candidate.RecentFolders ??= new List<string>();
        candidate.PendingMoves ??= new List<PendingMove>();
        candidate.AiTaskModels ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        candidate.AiProviderModels ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        candidate.AiLocalModels ??= new List<string>();
        candidate.AiExtraModels ??= new List<string>();
        candidate.Extraction ??= new ExtractionSettings();
        candidate.Audio ??= new AudioSettings();
        candidate.AutoRules ??= new List<AutoRule>();
        candidate.ArchiveFolder ??= string.Empty;
        candidate.ArchiveSubfolder ??= "scraps";
        candidate.PdfAnnotations ??= new MacPdfAnnotationSettings();
        candidate.Theme = MacThemeSettingsService.Normalize(candidate.Theme);
        candidate.AiProvider ??= LlmClientFactory.LmStudio;
        candidate.AiEndpoint ??= "http://localhost:1234";
        candidate.AiModel ??= string.Empty;
        candidate.AiProviderModels.TryAdd(LlmClientFactory.LmStudio, string.Empty);
        candidate.AiProviderModels.TryAdd(LlmClientFactory.Gemini, "gemini-3.5-flash-lite");
        candidate.AiProviderModels.TryAdd(LlmClientFactory.Claude, "claude-sonnet-5");
        candidate.AiProviderModels[candidate.AiProvider] = candidate.AiModel;
        if (candidate.AiProviderModels.Keys.Any(provider => provider is not (LlmClientFactory.LmStudio or LlmClientFactory.Gemini or LlmClientFactory.Claude)))
            return "La configuración contiene un proveedor de IA no compatible.";
        candidate.AiLocalModels = NormalizeModelNames(candidate.AiLocalModels);
        candidate.AiExtraModels = NormalizeModelNames(candidate.AiExtraModels);
        candidate.AiLanguage ??= "español";
        candidate.AiSummaryPrompt ??= string.Empty;
        candidate.AiTranslationPrompt ??= string.Empty;
        candidate.FeedPdfDirectory ??= string.Empty;
        candidate.FeedSummaryDirectory ??= string.Empty;
        candidate.CacheDirectory ??= string.Empty;
        candidate.FeedCustomCss ??= string.Empty;
        candidate.FeedProfile ??= "A4";
        if (!FeedCssService.IsSafeSelection(candidate.FeedCustomCss)) return "La hoja CSS seleccionada debe ser solo un nombre de archivo .css.";
        if (candidate.FeedCustomCss == FeedCssService.None) candidate.FeedCustomCss = string.Empty;
        candidate.FeedProfile = GetFeedPdfProfile(candidate.FeedProfile).Name;
        candidate.Audio.ProcessedFolder ??= string.Empty;
        candidate.Audio.ToolsFolder ??= string.Empty;
        candidate.Audio.InputFolder ??= string.Empty;
        candidate.Audio.Language ??= "es";
        candidate.Audio.WhisperModelFile ??= "ggml-large-v3-turbo.bin";
        candidate.Audio.SummaryPrompt ??= string.Empty;
        candidate.TranslatorAppPath ??= string.Empty;
        candidate.Extraction.ExtraTextExtensions ??= string.Empty;
        if (candidate.Bases.Count > 512 || candidate.Feeds.Count > 5000 || candidate.AutoRules.Count > 500)
            return "La configuración supera el número máximo admitido de bases, feeds o reglas.";
        if (MacOcrLanguages.Effective(candidate.OcrActive, candidate.OcrSpanish, candidate.OcrEnglish, candidate.OcrFrench).Count == 0)
            return "Selecciona al menos un idioma para OCR Vision.";
        if (candidate.OcrMaxPages is < 0 or > 100_000) return "El máximo de páginas de OCR debe estar entre 0 y 100 000.";
        var annotationError = candidate.PdfAnnotations.Validate();
        if (annotationError is not null) return annotationError;
        if (candidate.OcrRenderWidth is < 1000 or > 5000) return "El ancho de renderizado OCR debe estar entre 1000 y 5000 píxeles.";
        if (candidate.ScanThickness is < 0 or > 2 || candidate.ScanBackground is < 0 or > 2)
            return "Las opciones de calidad de OCR deben tener un valor de 0 a 2.";

        var roots = new HashSet<string>(PathComparer());
        foreach (var definition in candidate.Bases)
        {
            if (definition is null || string.IsNullOrWhiteSpace(definition.Name) || string.IsNullOrWhiteSpace(definition.BaseRoot) || !Path.IsPathRooted(definition.BaseRoot))
                return "Cada base necesita nombre y una ruta absoluta.";
            var root = Path.GetFullPath(definition.BaseRoot);
            if (!Directory.Exists(root)) return $"No existe la carpeta base: {root}";
            if (!roots.Add(root)) return $"La carpeta base está repetida: {root}";
            if (MacWritableFolderPolicy.Overlaps(root, dataDirectory) || MacWritableFolderPolicy.Overlaps(root, inboxDirectory))
                return "Una base importada se solapa con los datos internos o el Inbox de AnaquelMac.";
            if (ContainsDirectorySymlink(root, Path.GetPathRoot(root)!)) return $"La base atraviesa un enlace simbólico: {root}";
        }
        var baseRoots = candidate.Bases.Select(definition => definition.BaseRoot).ToArray();
        var archiveIssue = MacArchiveByDateService.Validate(candidate.ArchiveFolder, candidate.ArchiveSubfolder, baseRoots);
        if (archiveIssue is not null) return "Archivo por fecha no válido: " + archiveIssue;

        var feedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var feed in candidate.Feeds)
        {
            if (feed is null || string.IsNullOrWhiteSpace(feed.Name) || !Uri.TryCreate(feed.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                return "Todos los feeds necesitan nombre y una URL HTTP o HTTPS válida.";
            if (!feedUrls.Add(uri.ToString())) return $"La URL de feed está repetida: {uri}";
        }

        // The outputs may be inside a base, as in Anaquel for Windows (a shared profile from Windows usually has the cache there)
        foreach (var (label, path) in new[]
                 {
                     ("PDF de feeds", candidate.FeedPdfDirectory), ("resúmenes de feeds", candidate.FeedSummaryDirectory),
                     ("caché", candidate.CacheDirectory), ("procesado de audio", candidate.Audio.ProcessedFolder),
                 })
        {
            var error = MacWritableFolderPolicy.ValidateOutput(path);
            if (error is not null) return $"Ruta de {label}: {error}";
        }
        var toolsError = MacWritableFolderPolicy.Validate(candidate.Audio.ToolsFolder, baseRoots);
        if (toolsError is not null) return "Ruta de herramientas de audio: " + toolsError;
        foreach (var (label, path) in new[] { ("PDF de feeds", candidate.FeedPdfDirectory), ("resúmenes de feeds", candidate.FeedSummaryDirectory), ("caché", candidate.CacheDirectory) })
            if (!string.IsNullOrWhiteSpace(path) && !Directory.Exists(path)) return $"No existe la carpeta configurada para {label}: {path}";

        if (candidate.AiProvider is not (LlmClientFactory.LmStudio or LlmClientFactory.Gemini or LlmClientFactory.Claude))
            return "El proveedor de IA no es compatible.";
        if (candidate.AiProvider == LlmClientFactory.LmStudio &&
            (!Uri.TryCreate(candidate.AiEndpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https")))
            return "La URL de LM Studio debe usar HTTP o HTTPS.";
        if (double.IsNaN(candidate.AiTemperature) || double.IsInfinity(candidate.AiTemperature) || candidate.AiTemperature is < 0 or > 2)
            return "La temperatura de IA debe estar entre 0 y 2.";
        if (candidate.AiSummaryPrompt.Length > 100_000 || candidate.AiTranslationPrompt.Length > 100_000 || candidate.AiModel.Length > 500 ||
            candidate.AiLocalModels.Count > 500 || candidate.AiExtraModels.Count > 500 ||
            candidate.AiLocalModels.Any(model => model.Length > 500) || candidate.AiExtraModels.Any(model => model.Length > 500) ||
            candidate.AiProviderModels.Count > 3 || candidate.AiProviderModels.Values.Any(model => model.Length > 500))
            return "Un prompt o nombre de modelo supera el límite admitido.";
        foreach (var model in candidate.AiTaskModels.Values)
        {
            if (string.IsNullOrWhiteSpace(model)) return "Un modelo por tarea no tiene el formato Proveedor|modelo.";
            var parts = model.Split('|', 2);
            if (parts.Length != 2 || parts[1].Length == 0 || parts[1].Length > 500 ||
                parts[0] is not (LlmClientFactory.LmStudio or LlmClientFactory.Gemini or LlmClientFactory.Claude))
                return "Un modelo por tarea no tiene el formato Proveedor|modelo.";
        }
        foreach (var rule in candidate.AutoRules)
        {
            if (rule is null) return "Regla automática WPF no válida: vacía.";
            var issue = RuleEngine.Problem(rule);
            if (issue is not null) return "Regla automática WPF no válida: " + issue;
            if (rule.Action != "Rename")
            {
                try { _ = SharedProfileService.Resolve(rule.Destination, machineRoots); }
                catch (InvalidDataException ex) { return "Destino de regla automática no válido: " + ex.Message; }
            }
        }

        if (!string.IsNullOrWhiteSpace(candidate.TranslatorAppPath) && !MacAppBundleService.IsAppBundle(candidate.TranslatorAppPath))
            return "La ruta del traductor debe apuntar a una aplicación .app válida.";
        if (candidate.Extraction.TextMb < 0 || candidate.Extraction.XmlPartMb < 0 || candidate.Extraction.EpubChapterMb < 0 ||
            candidate.Extraction.ZipEntryMb < 0 || candidate.Extraction.ZipTotalMb < 0 || candidate.Extraction.ZipCharsM is < 0 or > 2000 ||
            candidate.Extraction.HighlightCharsM is < 0 or > 2000 || candidate.Extraction.PreviewCharsM is < 0 or > 2000)
            return "Los límites de extracción importados no son válidos.";
        return null;
    }

    private static List<string> NormalizeModelNames(IEnumerable<string>? values) => (values ?? Array.Empty<string>())
        .Where(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 500 && !value.Any(char.IsControl))
        .Select(value => value.Trim()).Where(value => value.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(500).ToList();

    private static bool IsAllowedFolder(string path, IReadOnlyList<IndexDefinition> bases, string inboxDirectory)
    {
        if (!Directory.Exists(path)) return false;
        var root = bases.Select(definition => definition.BaseRoot).Append(inboxDirectory).FirstOrDefault(candidate => IsWithinRoot(path, candidate));
        return root is not null && !ContainsDirectorySymlink(path, root);
    }

    private static List<SavedSearch> FilterImportedSavedSearches(IEnumerable<SavedSearch> searches,
        IReadOnlyList<IndexDefinition> bases, string inboxDirectory) => searches
        .Where(search => search is not null && (search.BaseRoot is null ||
            string.Equals(search.BaseRoot, "{Inbox}", StringComparison.Ordinal) || PathsEqual(search.BaseRoot, inboxDirectory) ||
            bases.Any(definition => PathsEqual(definition.BaseRoot, search.BaseRoot))) &&
            (search.FolderPath is null || IsAllowedFolder(search.FolderPath, bases, inboxDirectory)))
        .ToList();

    private static StringComparer PathComparer() => PathSemantics.Comparer;
}
