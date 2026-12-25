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
    private async Task ConfigureAiAsync()
    {
        var stored = new Dictionary<string, string?>();
        try
        {
            foreach (var provider in new[] { LlmClientFactory.LmStudio, LlmClientFactory.Gemini, LlmClientFactory.Claude })
                stored[provider] = await Task.Run(() => _aiSecrets.Get(provider));
        }
        catch (Exception ex) { _status.Text = "No se pudo consultar el Llavero: " + ex.Message; return; }
        var settings = await new AiSettingsDialog(_config.AiProvider, _config.AiEndpoint, _config.AiModel, stored,
            _config.AiTaskModels, _config.AiTemperature, _config.AiLanguage, _config.AiSummaryPrompt, _config.AiTranslationPrompt,
            _config.FeedSummaryDirectory, _config.AiLocalModels, _config.AiExtraModels, _config.AiProviderModels, _config.LmStudioNativeApi,
            _config.AskBeforeFallback)
            .ShowDialog<AiSettingsSelection?>(this);
        if (settings is null) return;
        if (!string.IsNullOrWhiteSpace(settings.SummaryDirectory))
        {
            var outputDirectory = Path.GetFullPath(settings.SummaryDirectory);
            if (!Directory.Exists(outputDirectory)) { _status.Text = "La carpeta de resúmenes no existe."; return; }
            if (new DirectoryInfo(outputDirectory).LinkTarget is not null || ContainsDirectorySymlink(outputDirectory, Path.GetPathRoot(outputDirectory)!))
            { _status.Text = "La carpeta de resúmenes no puede atravesar enlaces simbólicos."; return; }
        }
        try
        {
            if (settings.RemoveSecret) await Task.Run(() => _aiSecrets.Delete(settings.Provider));
            else if (settings.NewSecret is not null) await Task.Run(() => _aiSecrets.Set(settings.Provider, settings.NewSecret));
        }
        catch (Exception ex) { _status.Text = "No se pudieron guardar las credenciales: " + ex.Message; return; }
        _config.AiProvider = settings.Provider;
        _config.AiEndpoint = settings.Endpoint;
        _config.AiModel = settings.Model;
        _config.AiProviderModels = settings.ProviderModels;
        _config.AiTaskModels = settings.TaskModels;
        _config.AiLocalModels = settings.LocalModels;
        _config.AiExtraModels = settings.ExtraModels;
        _config.AiTemperature = settings.Temperature;
        _config.LmStudioNativeApi = settings.LmStudioNativeApi;
        _config.AskBeforeFallback = settings.AskBeforeFallback;
        _config.AiLanguage = settings.Language;
        _config.AiSummaryPrompt = settings.SummaryPrompt;
        _config.AiTranslationPrompt = settings.TranslationPrompt;
        _config.FeedSummaryDirectory = settings.SummaryDirectory;
        SaveConfig();
        _status.Text = settings.Provider == LlmClientFactory.LmStudio
            ? $"LM Studio configurado: {settings.Model} en {settings.Endpoint}."
            : $"{settings.Provider} configurado con el modelo {settings.Model}; la clave se guarda en el Llavero.";
    }

    /// <summary>The AI settings of this Mac in the shape the core's factory takes (the provider models live in <c>AiProviderModels</c>; the active provider's is <c>AiModel</c>).</summary>
    private AiSettings ToAiSettings()
    {
        string ModelOf(string provider) => string.Equals(provider, _config.AiProvider, StringComparison.OrdinalIgnoreCase)
            ? _config.AiModel?.Trim() ?? ""
            : _config.AiProviderModels.TryGetValue(provider, out var model) ? model?.Trim() ?? "" : "";
        return new AiSettings
        {
            Provider = _config.AiProvider, LmStudioUrl = _config.AiEndpoint,
            LmStudioModel = ModelOf(LlmClientFactory.LmStudio), GeminiModel = ModelOf(LlmClientFactory.Gemini), ClaudeModel = ModelOf(LlmClientFactory.Claude),
            Temperature = _config.AiTemperature, Language = _config.AiLanguage, TaskModels = _config.AiTaskModels,
            AskBeforeFallback = _config.AskBeforeFallback, LmStudioNativeApi = _config.LmStudioNativeApi, LmStudioProfiles = _config.LmStudioProfiles,
        };
    }

    /// <summary>The client and model for a task (see <see cref="AiClientFactory"/>), with the keys from the Keychain.</summary>
    private async Task<AiClientSelection> CreateAiClientAsync(string task)
    {
        var ai = ToAiSettings();
        var problems = new List<string>();
        var (client, model) = await Task.Run(() => AiClientFactory.Create(ai, provider => _aiSecrets.Get(provider) ?? "", problems, task, AskFallbackAsync));
        if (client is null) throw new LlmException(problems.Count > 0 ? problems[0] : "Configura un modelo para esta tarea en «Configurar IA…».");
        return new AiClientSelection(client, model, _config.AiTemperature, _config.AiLanguage);
    }

    /// <summary>Asks over the window in front (or the main one) whether to go on with the default model; called from any thread. «No» is the default.</summary>
    private Task<bool> AskFallbackAsync(string message) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var owner = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
            .Windows.FirstOrDefault(window => window.IsActive && window.IsVisible) ?? this;
        var answer = await new FallbackConfirmationDialog(message).ShowDialog<bool?>(owner) == true;
        MacAppLog.Info("IA: " + (answer ? "se sigue con el modelo predeterminado" : "no se usa el modelo predeterminado"));
        return answer;
    });

    private bool HasAiModel(string task)
    {
        var model = _config.AiModel;
        if (_config.AiTaskModels.TryGetValue(task, out var spec) && !string.IsNullOrWhiteSpace(spec))
        {
            var separator = spec.IndexOf('|');
            if (separator >= 0 && separator < spec.Length - 1) model = spec[(separator + 1)..];
        }
        if (!string.IsNullOrWhiteSpace(model)) return true;
        _status.Text = $"Configura un modelo para {task} desde «Configurar IA…».";
        return false;
    }
}
