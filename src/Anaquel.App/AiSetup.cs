using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Scrinium.Ai;

namespace Anaquel
{
    /// <summary>Builds the language-model client chosen in Configuración › IA, with its key from the secret store.</summary>
    internal static class AiSetup
    {
        public static string SecretFor(string provider)
        {
            switch (provider)
            {
                case LlmClientFactory.Gemini: return SecretNames.GeminiKey;
                case LlmClientFactory.Claude: return SecretNames.ClaudeKey;
                default: return SecretNames.LmStudioToken;
            }
        }

        public static string ModelFor(AiSettings ai) => AiClientFactory.ModelFor(ai);

        /// <summary>
        /// The client and model for a task: the one chosen for it in Configuración › IA, or the default one (see <see cref="AiClientFactory"/>), with the key from the
        /// secret store of this computer.
        /// </summary>
        public static (ILlmClient Client, string Model) Create(Config config, SecretStore secrets, List<string> problems, string task) =>
            AiClientFactory.Create(config.Ai, provider => secrets.Get(SecretFor(provider)), problems, task, AskFallback);

        /// <summary>Asks in the window in front (or the main one) whether to go on with the default model; called from any thread.</summary>
        static Task<bool> AskFallback(string message)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return Task.FromResult(false);
            return app.Dispatcher.InvokeAsync(() =>
            {
                var owner = app.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
                var answer = owner != null && owner.IsVisible
                    ? System.Windows.MessageBox.Show(owner, message, "IA", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No)
                    : System.Windows.MessageBox.Show(message, "IA", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No);
                AppLog.Info("IA: " + (answer == System.Windows.MessageBoxResult.Yes ? "se sigue con el modelo por defecto" : "no se usa el modelo por defecto"));
                return answer == System.Windows.MessageBoxResult.Yes;
            }).Task;
        }

        /// <summary>The default client and model, or (null, null) after adding what is missing to <paramref name="problems"/>.</summary>
        public static (ILlmClient Client, string Model) Create(Config config, SecretStore secrets, List<string> problems) =>
            AiClientFactory.CreateDefault(config.Ai, provider => secrets.Get(SecretFor(provider)), problems, null);
    }
}
