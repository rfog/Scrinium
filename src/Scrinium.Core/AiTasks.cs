using System;
using Scrinium.Core.Platform;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;

namespace Scrinium.Core
{
    /// <summary>The jobs that can have their own model.</summary>
    internal static class AiTasks
    {
        public const string Summary = "summary";
        public const string Translate = "translate";
        public const string Ask = "ask";

        /// <summary>The topics of a project (and later its report). Meant for the local model: see <see cref="AiClientFactory.Create"/>.</summary>
        public const string Projects = "projects";

        /// <summary>Needs a model that sees pictures; see <see cref="HandwritingReader.ModelFor"/>, which puts none behind it.</summary>
        public const string Handwriting = "handwriting";

        public static readonly string[] All = { Summary, Translate, Ask, Projects, Handwriting };

        public static string Label(string task) =>
            task == Summary ? "Resumir (feeds, documentos y audios)" : task == Translate ? "Traducir (feeds y documentos)" : task == Projects ? "Documentalista (proyectos)" : task == Handwriting ? "Leer manuscritos (un modelo que vea imágenes)" : "Preguntar a tus documentos";
    }

    /// <summary>"Provider|model" strings: one model of one provider.</summary>
    internal static class AiModels
    {
        public static string Spec(string provider, string model) => provider + "|" + model;

        public static bool TryParse(string spec, out string provider, out string model)
        {
            provider = model = "";
            var bar = (spec ?? "").IndexOf('|');
            if (bar <= 0 || bar == spec.Length - 1) return false;
            provider = spec.Substring(0, bar);
            model = spec.Substring(bar + 1);
            return provider == LlmClientFactory.LmStudio || provider == LlmClientFactory.Gemini || provider == LlmClientFactory.Claude;
        }

        public static string ProviderName(string provider) =>
            provider == LlmClientFactory.Gemini ? "Gemini" : provider == LlmClientFactory.Claude ? "Claude" : "LM Studio";

        public static string Label(string spec) => TryParse(spec, out var provider, out var model) ? ProviderName(provider) + " · " + model : spec;

        /// <summary>
        /// The models to pick from: the one chosen for each provider (a cloud provider offers hundreds, so only the ones in use), every local
        /// LM Studio model, and the ones added by hand. No duplicates.
        /// </summary>
        public static List<string> Candidates(string lmStudioModel, string geminiModel, string claudeModel, IEnumerable<string> local, IEnumerable<string> extra)
        {
            var specs = new List<string>();
            void Add(string spec) { if (TryParse(spec, out _, out _) && !specs.Contains(spec, StringComparer.Ordinal)) specs.Add(spec); }
            if (!string.IsNullOrWhiteSpace(lmStudioModel)) Add(Spec(LlmClientFactory.LmStudio, lmStudioModel.Trim()));
            foreach (var m in local ?? Enumerable.Empty<string>()) Add(Spec(LlmClientFactory.LmStudio, m));
            if (!string.IsNullOrWhiteSpace(geminiModel)) Add(Spec(LlmClientFactory.Gemini, geminiModel.Trim()));
            if (!string.IsNullOrWhiteSpace(claudeModel)) Add(Spec(LlmClientFactory.Claude, claudeModel.Trim()));
            foreach (var spec in extra ?? Enumerable.Empty<string>()) Add(spec);
            return specs;
        }
    }

    /// <summary>
    /// The model of a task with the default one behind it: if the task's model cannot answer (LM Studio is off, a key was removed) the same
    /// request goes to the default model, the problem is logged once, and the rest of that run stays on the default instead of waiting for
    /// timeouts again. With <c>confirm</c> (Configuración › IA, on by default) the user is asked first, once per run: the default may be a paid
    /// cloud model. Requests made at the same time share the one answer; saying no fails the request with the task model's error and sends nothing to
    /// the default model, and later requests of the run try the task model again but do not ask.
    /// </summary>
    internal sealed class FallbackLlmClient : ILlmClient, IActiveLlmClient, IBoundedLlmClient
    {
        readonly ILlmClient _primary, _fallback;
        readonly string _primaryModel, _fallbackModel;
        readonly Func<string, Task<bool>> _confirm;
        readonly object _gate = new object();
        readonly string _fallbackRole;
        Task<bool> _decision; // the answer of the one question of this run (null = not asked yet)
        int _failed;

        /// <param name="fallbackRole">What the log calls the model behind («el modelo por defecto», «el modelo online de respaldo»).</param>
        public FallbackLlmClient(ILlmClient primary, string primaryModel, ILlmClient fallback, string fallbackModel, Func<string, Task<bool>> confirm = null, string fallbackRole = "el modelo por defecto")
        {
            _fallbackRole = fallbackRole;
            _primary = primary;
            _primaryModel = primaryModel;
            _fallback = fallback;
            _fallbackModel = fallbackModel;
            _confirm = confirm;
        }

        public string DisplayName => UsedFallback ? _fallback.DisplayName : _primary.DisplayName;

        public int MaxInputChars => Math.Min(_primary.MaxInputChars, _fallback.MaxInputChars);

        public string ActiveModel => UsedFallback ? _fallbackModel : _primaryModel;

        public bool UsedFallback => Volatile.Read(ref _failed) != 0;

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => _primary.ListModelsAsync(ct);

        public Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct) =>
            AskAsync((client, its) => client.CompleteAsync(system, prompt, its, temperature, ct), false);

        public Task<string> CompleteBoundedAsync(string system, string prompt, string model, double temperature, int maxOutputTokens, CancellationToken ct) =>
            AskAsync((client, its) => client is IBoundedLlmClient bounded
                ? bounded.CompleteBoundedAsync(system, prompt, its, temperature, maxOutputTokens, ct)
                : client.CompleteAsync(system, prompt, its, temperature, ct), true);

        /// <param name="bounded">Who asks deals with a bad answer by asking for less: it does not mean the model does not respond.</param>
        async Task<string> AskAsync(Func<ILlmClient, string, Task<string>> ask, bool bounded)
        {
            if (UsedFallback) return await ask(_fallback, _fallbackModel).ConfigureAwait(false);
            try { return await ask(_primary, _primaryModel).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (LlmException ex) when (bounded && ex.AnswerProblem) { throw; }
            catch (Exception ex)
            {
                var primary = _primary.DisplayName + " · " + _primaryModel;
                var fallback = _fallback.DisplayName + " · " + _fallbackModel;
                if (_confirm != null)
                {
                    Task<bool> decision;
                    lock (_gate)
                    {
                        if (_decision == null) PlatformServices.Log.Warn("El modelo de la tarea (" + primary + ") no respondió (" + ex.Message + "); se pregunta si usar el de por defecto (" + fallback + ")");
                        decision = _decision ?? (_decision = _confirm(
                            "El modelo de la tarea (" + primary + ") no responde:\n" + ex.Message +
                            "\n\n¿Seguir con el modelo por defecto (" + fallback + ")?"));
                    }
                    if (!await decision.ConfigureAwait(false))
                        throw new LlmException("El modelo " + primary + " no respondió (" + ex.Message + ") y se decidió no usar el de por defecto.", ex);
                }
                if (Interlocked.Exchange(ref _failed, 1) == 0)
                    PlatformServices.Log.Warn("El modelo de la tarea (" + primary + ") no respondió (" + ex.Message + "); se usa " + _fallbackRole + " (" + fallback + ")");
                return await ask(_fallback, _fallbackModel).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Builds the language-model client of a task from Configuración › IA: its own model when one is set, with the default one behind it. The provider's
    /// key comes from the platform's secret store through <c>secretFor</c>.
    /// </summary>
    internal static class AiClientFactory
    {
        public static string ModelFor(AiSettings ai)
        {
            switch (ai.Provider)
            {
                case LlmClientFactory.Gemini: return ai.GeminiModel;
                case LlmClientFactory.Claude: return ai.ClaudeModel;
                default: return ai.LmStudioModel;
            }
        }

        /// <summary>
        /// The client and model for a task: the one chosen for it, or the default. A task model that cannot be set up (missing key) falls back to the default
        /// here; one that fails when asked falls back inside <see cref="FallbackLlmClient"/>. (null, null) after adding what is missing to <paramref name="problems"/>.
        /// </summary>
        public static (ILlmClient Client, string Model) Create(AiSettings ai, Func<string, string> secretFor, List<string> problems, string task, Func<string, Task<bool>> askFallback)
        {
            var mainProblems = new List<string>();
            var main = CreateDefault(ai, secretFor, mainProblems, task);
            (ILlmClient Client, string Model) Main() { problems.AddRange(mainProblems); return main; }
            if (task == null) return Main();

            if (ai.TaskModels == null || !ai.TaskModels.TryGetValue(task, out var spec) || string.IsNullOrWhiteSpace(spec)) return Main();
            if (!AiModels.TryParse(spec, out var provider, out var model)) return Main();
            if (provider == ai.Provider && string.Equals(model, main.Model, StringComparison.Ordinal)) return Main(); // the same as the default

            // A project is for the local model: its text does not go on to a cloud one without asking, whatever the setting says
            var keepLocal = task == AiTasks.Projects && provider == LlmClientFactory.LmStudio && ai.Provider != LlmClientFactory.LmStudio;
            try
            {
                var client = LlmClientFactory.Create(provider, ai.LmStudioUrl, secretFor(provider), ai.LmStudioOptions(task));
                // The default being unusable (a server without the cloud key) only means there is nothing behind the task's model, not that the task cannot run
                if (mainProblems.Count > 0)
                {
                    PlatformServices.Log.Warn("IA: la tarea «" + task + "» usa " + AiModels.Label(spec) + " sin modelo de reserva: " + string.Join(" ", mainProblems));
                    return (client, model);
                }
                PlatformServices.Log.Info("IA: la tarea «" + task + "» usa " + AiModels.Label(spec) + " (por defecto: " + AiModels.Label(AiModels.Spec(ai.Provider, main.Model)) + ")");
                return (new FallbackLlmClient(client, model, main.Client, main.Model, ai.AskBeforeFallback || keepLocal ? askFallback : null), model);
            }
            catch (LlmException ex)
            {
                if (keepLocal) { problems.Add("No se pudo preparar " + AiModels.Label(spec) + ": " + ex.Message); return (null, null); }
                PlatformServices.Log.Warn("IA: no se pudo preparar " + AiModels.Label(spec) + " para «" + task + "» (" + ex.Message + "); se usa el modelo por defecto");
                return Main();
            }
        }

        /// <summary>
        /// The cloud provider a question may be sent to when the user asks for it: the default one if it is in the cloud, else Gemini, else Claude; only one
        /// whose key this program has. Null when there is none.
        /// </summary>
        public static string OnlineProvider(AiSettings ai, Func<string, string> secretFor)
        {
            var order = new List<string> { LlmClientFactory.Gemini, LlmClientFactory.Claude };
            if (ai.Provider == LlmClientFactory.Claude) order.Reverse();
            return order.FirstOrDefault(provider => !string.IsNullOrWhiteSpace(secretFor(provider)) &&
                !string.IsNullOrWhiteSpace(provider == LlmClientFactory.Gemini ? ai.GeminiModel : ai.ClaudeModel));
        }

        /// <summary>Whether the task runs on LM Studio: its own model if it has one, else the default.</summary>
        public static bool UsesLocalModel(AiSettings ai, string task) =>
            ai.TaskModels != null && task != null && ai.TaskModels.TryGetValue(task, out var spec) && !string.IsNullOrWhiteSpace(spec)
                ? spec.StartsWith(LlmClientFactory.LmStudio + "|", StringComparison.Ordinal)
                : ai.Provider == LlmClientFactory.LmStudio;

        static readonly System.Net.Http.HttpClient Probe = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        /// <summary>
        /// Whether LM Studio answers at all, in 5 seconds at most (any answer, even a refusal, means it is awake). True when the task does not use it. Away from home the laptop
        /// that serves it may be off or out of the VPN, and then a request does not fail: it hangs until the system gives up.
        /// </summary>
        public static async Task<bool> LocalModelAnswersAsync(AiSettings ai, string task, CancellationToken ct)
        {
            if (!UsesLocalModel(ai, task) || string.IsNullOrWhiteSpace(ai.LmStudioUrl)) return true;
            var root = ai.LmStudioUrl.Trim().TrimEnd('/');
            if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root = root.Substring(0, root.Length - 3);
            try
            {
                using (await Probe.GetAsync(root + "/v1/models", System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false)) return true;
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException || ex is UriFormatException || ex is InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                return false;
            }
        }

        /// <summary>"Gemini · model" of <see cref="OnlineProvider"/>, or null.</summary>
        public static string OnlineLabel(AiSettings ai, Func<string, string> secretFor) =>
            OnlineProvider(ai, secretFor) is { } provider ? AiModels.Label(AiModels.Spec(provider, provider == LlmClientFactory.Gemini ? ai.GeminiModel : ai.ClaudeModel)) : null;

        /// <summary>The cloud client and model of <see cref="OnlineProvider"/>, with nothing behind it; (null, null) after saying why in <paramref name="problems"/>.</summary>
        public static (ILlmClient Client, string Model) CreateOnline(AiSettings ai, Func<string, string> secretFor, List<string> problems)
        {
            var provider = OnlineProvider(ai, secretFor);
            if (provider == null)
            {
                problems.Add("Este equipo no tiene la clave de un modelo online (Gemini o Claude).");
                return (null, null);
            }
            try { return (LlmClientFactory.Create(provider, ai.LmStudioUrl, secretFor(provider)), provider == LlmClientFactory.Gemini ? ai.GeminiModel : ai.ClaudeModel); }
            catch (LlmException ex)
            {
                problems.Add(ex.Message);
                return (null, null);
            }
        }

        /// <summary>The default client and model, or (null, null) after adding what is missing to <paramref name="problems"/>.</summary>
        public static (ILlmClient Client, string Model) CreateDefault(AiSettings ai, Func<string, string> secretFor, List<string> problems, string task)
        {
            var model = ModelFor(ai);
            if (string.IsNullOrWhiteSpace(model)) problems.Add("No hay modelo de IA elegido (Configuración › IA › Listar modelos).");

            try { return (LlmClientFactory.Create(ai.Provider, ai.LmStudioUrl, secretFor(ai.Provider), ai.LmStudioOptions(task)), model); }
            catch (LlmException ex)
            {
                problems.Add(ex.Message + " (Configuración › IA)");
                return (null, null);
            }
        }
    }
}
