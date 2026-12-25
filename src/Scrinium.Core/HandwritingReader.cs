using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;
using Scrinium.Core.Platform;

namespace Scrinium.Core
{
    /// <summary>The model that reads handwriting, and whether the pages leave for a cloud service.</summary>
    internal sealed class HandwritingModel
    {
        public ILlmClient Client;
        public string Provider;
        public string Model;
        public bool IsCloud => Provider != LlmClientFactory.LmStudio;
        public string Label => AiModels.Label(AiModels.Spec(Provider, Model));
    }

    internal sealed class HandwritingResult
    {
        /// <summary>One per page that was tried; "" = nothing written on it, null = it could not be read.</summary>
        public List<string> Pages = new List<string>();
        public int Total;
        public string Problem;

        public int Doubts => Pages.Where(p => p != null).Sum(p => Regex.Matches(p, @"\[\?\]|\[ilegible\]", RegexOptions.IgnoreCase).Count);
        public int Read => Pages.Count(p => p != null);

        /// <summary>For the index: the words alone, without the marks of doubt.</summary>
        public string PlainText => string.Join("\n\n", Pages.Where(p => !string.IsNullOrEmpty(p))
            .Select(p => Regex.Replace(p, @"\s*\[\?\]|\[ilegible\]|\*\*", "", RegexOptions.IgnoreCase).Trim())).Trim();
    }

    /// <summary>
    /// Reads pages written by hand with a model that sees pictures; no OCR does. Measured with the user's own notes: the cloud models get
    /// 96-98 % of the words, the local ones 80-94 %, and all of them put a plausible word where they do not understand one.
    /// </summary>
    internal static class HandwritingReader
    {
        /// <summary>Longer side of the picture of a page. The size it was measured with; larger ones cost more and the providers shrink them.</summary>
        public const int PageSide = 1600;

        const string Blank = "[página en blanco]";
        const string System = "Transcribes páginas manuscritas con fidelidad.";

        internal const string Prompt = @"Transcribe esta página manuscrita.

- Conserva el idioma de cada parte: no traduzcas.
- Sigue el sentido de las frases para decidir entre dos lecturas parecidas, pero no cambies lo escrito por algo que suene mejor.
- Escribe completas las palabras abreviadas o sin terminar.
- Una palabra partida entre el final de una línea y el principio de la siguiente va junta y sin guion. Une las líneas de un mismo párrafo.
- Separa los párrafos con una línea en blanco. Los títulos (subrayados, en otro color o en mayúsculas), en negrita con ** **.
- Incluye también el texto impreso. No copies lo tachado.
- Después de cada palabra de la que no estés seguro pon [?]. Es importante: quien lo lea se fiará de todo lo que no lleve esa marca. Si una palabra no se puede leer, escribe [ilegible].
- No resumas, no expliques nada y no añadas nada.

Responde solo con la transcripción. Si la página no tiene nada escrito, responde solo: " + Blank;

        /// <summary>
        /// The model chosen for handwriting; if none is, a cloud one whose key is here, and if there is none either, the local one. Never with another behind it:
        /// private pages meant for the local model must not end up in the cloud because it did not answer. Null after adding why to <paramref name="problems"/>.
        /// </summary>
        public static HandwritingModel ModelFor(AiSettings ai, Func<string, string> secretFor, List<string> problems)
        {
            string provider, model;
            if (ai.TaskModels == null || !ai.TaskModels.TryGetValue(AiTasks.Handwriting, out var spec) || !AiModels.TryParse(spec, out provider, out model))
            {
                provider = AiClientFactory.OnlineProvider(ai, secretFor) ?? LlmClientFactory.LmStudio;
                model = provider == LlmClientFactory.Gemini ? ai.GeminiModel : provider == LlmClientFactory.Claude ? ai.ClaudeModel : ai.LmStudioModel;
            }
            if (string.IsNullOrWhiteSpace(model)) { problems.Add("No hay modelo para leer manuscritos (Configuración › IA)."); return null; }
            try
            {
                return new HandwritingModel { Client = LlmClientFactory.Create(provider, ai.LmStudioUrl, secretFor(provider), ai.LmStudioOptions(AiTasks.Handwriting)), Provider = provider, Model = model };
            }
            catch (LlmException ex) { problems.Add(ex.Message + " (Configuración › IA)"); return null; }
        }

        /// <param name="drawPage">The JPEG of a page, from 1.</param>
        public static async Task<HandwritingResult> ReadAsync(HandwritingModel model, int pages, Func<int, CancellationToken, Task<byte[]>> drawPage, IProgress<string> progress, CancellationToken ct)
        {
            var result = new HandwritingResult { Total = pages };
            for (var page = 1; page <= pages; page++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report("página " + page + " de " + pages);
                var picture = await drawPage(page, ct).ConfigureAwait(false);
                try
                {
                    var text = await AskAsync(model, picture, ct).ConfigureAwait(false);
                    result.Pages.Add(Clean(text));
                }
                catch (LlmException ex)
                {
                    PlatformServices.Log.Warn("Manuscrito: página " + page + ": " + ex.Message);
                    if (result.Read == 0) throw; // a wrong key or a model without vision: the rest would fail too
                    result.Problem = ex.Message;
                    // One page can be refused on its own account; two in a row are the service, and what was read is kept
                    if (result.Pages[result.Pages.Count - 1] == null) break;
                    result.Pages.Add(null);
                }
            }
            return result;
        }

        static async Task<string> AskAsync(HandwritingModel model, byte[] picture, CancellationToken ct)
        {
            if (!(model.Client is IVisionLlmClient vision)) throw new LlmException(model.Label + " no admite imágenes.");
            for (var attempt = 1; ; attempt++)
            {
                try { return await vision.ReadImageAsync(System, Prompt, picture, picture.Length > 1 && picture[0] == 0x89 && picture[1] == 0x50 ? "image/png" : "image/jpeg", model.Model, ct).ConfigureAwait(false); }
                catch (LlmException ex) when (attempt < 3 && Regex.IsMatch(ex.Message, @"^HTTP (429|5\d\d)"))
                {
                    await Task.Delay(TimeSpan.FromSeconds(RetrySeconds * attempt), ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Only for tests.</summary>
        internal static double RetrySeconds = 10;

        internal static string Clean(string text)
        {
            text = Regex.Replace(text ?? "", @"(?s)<think>.*?</think>", "").Replace("\r\n", "\n").Trim();
            var fenced = Regex.Match(text, @"(?s)^```\w*\n(.*?)\n?```$");
            if (fenced.Success) text = fenced.Groups[1].Value.Trim();
            return string.Equals(text.Trim('.', ' '), Blank, StringComparison.OrdinalIgnoreCase) ? "" : text;
        }

        /// <summary>The note for the Inbox.</summary>
        /// <param name="link">The link to a page of the document (0 = the document), or "" when it can have none.</param>
        public static string Note(string title, HandwritingResult result, HandwritingModel model, Func<int, string> link, DateTime when)
        {
            var note = new StringBuilder();
            note.Append("# ").Append(title).Append(" (manuscrito)\n\n");
            for (var i = 0; i < result.Pages.Count; i++)
            {
                if (result.Total > 1)
                {
                    var url = link(i + 1);
                    var name = "Página " + (i + 1);
                    note.Append("## ").Append(string.IsNullOrEmpty(url) ? name : "[" + name + "](" + url + ")").Append("\n\n");
                }
                note.Append(result.Pages[i] == null ? "*(no se pudo leer esta página)*" : result.Pages[i].Length == 0 ? "*(página en blanco)*" : result.Pages[i]).Append("\n\n");
            }
            if (result.Pages.Count < result.Total) note.Append("*(faltan las páginas ").Append(result.Pages.Count + 1).Append(" a ").Append(result.Total).Append(")*\n\n");

            note.Append("---\n\n");
            var document = link(0);
            if (!string.IsNullOrEmpty(document)) note.Append("**Documento:** <").Append(document).Append(">\n\n");
            note.Append("<small><em>Leído con ").Append(model.Label).Append(" el ").Append(when.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture))
                .Append(". Puede haber palabras mal leídas sin marcar; las dudosas llevan [?] (").Append(result.Doubts).Append(").</em></small>\n");
            return note.ToString();
        }

        /// <summary>What is asked before pages are sent to a cloud service.</summary>
        public static string CloudQuestion(HandwritingModel model, int documents, int pages) =>
            "Se van a enviar " + (pages == 1 ? "1 página" : pages + " páginas") + (documents > 1 ? " de " + documents + " documentos" : "") + " a " + model.Label +
            ", un servicio en la nube, con tu clave.\n\nPara que no salgan de tu red, elige un modelo de LM Studio que vea imágenes en Configuración › IA › «Leer manuscritos» (se equivoca más).\n\n¿Enviarlas?";
    }
}
