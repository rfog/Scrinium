using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Search.Indexing;

namespace Scrinium.Core.Projects
{
    /// <summary>What the model read in one source: the facts with the passage each comes from, and what goes against the draft.</summary>
    internal sealed class SourceCard
    {
        public int Number;
        public ProjectSource Source;
        public string FullPath;
        public string Link;

        /// <summary>The passages the model was given, numbered from 1.</summary>
        public List<string> Passages = new List<string>();
        public string Gives = "";
        public readonly List<(string Fact, int Passage, bool InDraft)> Facts = new List<(string, int, bool)>();
        public readonly List<(string Draft, string Document, int Passage)> Contradictions = new List<(string, string, int)>();

        /// <summary>Whether the model gave a card that could be used.</summary>
        public bool Read;
    }

    /// <summary>
    /// The report of a project, made of the documents the user has marked as sources, not of everything found: the user has already sifted
    /// them (decision of 21/12/2026). The model only handles numbers: the links, names and quotes are put by the program from them, and a number that is not there is
    /// dropped. Nothing is written until the end, so stopping leaves no half report; each report is a new file, the ones before stay.
    /// </summary>
    internal static class ProjectReport
    {
        const string SystemPrompt = "Eres un documentalista que ayuda a alguien que está escribiendo un texto. Usas solo lo que dicen los fragmentos y las fichas que se te dan, sin añadir nada de tu cosecha.";
        const int DraftChars = 7000;
        const int MaxPassages = 10;
        const int QuoteChars = 280;
        const int MaxFacts = 8;

        /// <param name="link">The scrinium:// link of a document, or null when it cannot have one.</param>
        /// <returns>The path of the report written in the project's Informes folder.</returns>
        public static async Task<string> WriteAsync(IDocumentIndex index, Project project, ProjectPlaces places, ProjectText draft, ILlmClient client, string model,
            Func<string, string> link, Action<string> progress, CancellationToken ct)
        {
            if (project.Sources.Count == 0) throw new InvalidOperationException("No hay fuentes: marca con «Sirve» los documentos que quieras en el informe.");
            var warnings = new List<string>();
            var budget = Math.Max(6000, Math.Min(client.MaxInputChars, 60000) - 3000);
            var draftText = "";
            if (draft.Files.Count == 0) warnings.Add("La carpeta del proyecto no tiene texto propio: no se ha podido comparar nada con un borrador.");
            else
            {
                draftText = draft.Parts(Math.Min(DraftChars, budget / 3), 1, out var cut).FirstOrDefault() ?? "";
                if (cut) warnings.Add("El borrador es largo: para compararlo con las fuentes solo se ha usado su principio.");
            }

            // 1. Each source, read by the model
            var cards = new List<SourceCard>();
            var missing = new List<string>();
            var unread = new List<string>();
            foreach (var source in project.Sources)
            {
                ct.ThrowIfCancellationRequested();
                var path = places.Resolve(source.Path);
                if (path == null || !File.Exists(path)) { missing.Add(source.Name); continue; }
                var card = new SourceCard { Number = cards.Count + 1, Source = source, FullPath = path };
                cards.Add(card);
                progress?.Invoke("Leyendo las fuentes: " + card.Number + " de " + project.Sources.Count + ", «" + source.Name + "»…");
                var room = budget - draftText.Length - 2500;
                card.Passages = await Task.Run(() => PassagesOf(index, project, source, path, room), ct).ConfigureAwait(false);
                if (card.Passages.Count > 0) await ReadAsync(client, model, project, draftText, card, ct).ConfigureAwait(false);
                if (!card.Read) unread.Add(source.Name);
            }
            if (missing.Count > 0) warnings.Add("No están en este equipo o ya no existen: " + string.Join(", ", missing) + ".");
            if (unread.Count > 0) warnings.Add("Sin leer por el modelo (sin texto, o no respondió como debía): " + string.Join(", ", unread) + ". Salen solo con su fragmento.");
            if (cards.Count == 0) throw new InvalidOperationException("Ninguna de las fuentes está en este equipo.");
            foreach (var card in cards) card.Link = link(card.FullPath);

            // 2. What the sources say, topic by topic, written from the cards and not from the documents
            var groups = cards.GroupBy(c => string.IsNullOrWhiteSpace(c.Source.Topic) ? "Otras fuentes" : c.Source.Topic.Trim()).OrderBy(g => g.Key.StartsWith(Project.CentralName, StringComparison.Ordinal) ? 0 : 1).ToList();
            var sections = new List<(string Title, string Text, List<SourceCard> Cards)>();
            for (var i = 0; i < groups.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke("Redactando: tema " + (i + 1) + " de " + groups.Count + ", «" + groups[i].Key + "»…");
                var read = groups[i].Where(c => c.Read).ToList();
                var text = read.Count == 0 ? "" : await TopicAsync(client, model, project, groups[i].Key, read, ct).ConfigureAwait(false);
                sections.Add((groups[i].Key, text, groups[i].ToList()));
            }

            var written = sections.Where(s => s.Text.Length > 0).Select(s => (s.Title, s.Text)).ToList();
            var summary = "";
            if (written.Count > 0)
            {
                progress?.Invoke("Escribiendo el resumen…");
                summary = await SummaryAsync(client, model, project, written, budget, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();

            return Save(project, Compose(project, cards, sections, summary, warnings, LlmModels.Used(client, model), DateTime.Now));
        }

        /// <summary>The passages of a source that say most about what it was kept for, in their order, with the one it was kept by always in.</summary>
        internal static List<string> PassagesOf(IDocumentIndex index, Project project, ProjectSource source, string path, int budget)
        {
            string text = null;
            try { text = index.TryGetIndexedContent(path) is { Length: > 0 } indexed ? indexed : AskService.ReadFile(index, path); }
            catch (Exception ex) { PlatformServices.Log.Warn("Informe: no se pudo leer " + path + ": " + ex.Message); }
            var kept = Clean(source.Passage);
            if (string.IsNullOrWhiteSpace(text)) return kept.Length > 0 ? new List<string> { kept } : new List<string>();

            var chunks = AskService.Chunk(text).Select(Clean).Where(c => c.Length > 0).ToList();
            var topicTerms = project.Topics.FirstOrDefault(t => t.Title == source.Topic)?.Terms ?? new List<string>();
            var terms = new TermSet((source.Terms ?? new List<string>()).Concat(topicTerms).Concat(project.Words).Distinct(StringComparer.OrdinalIgnoreCase));
            var scored = chunks.Select((c, at) => (At: at, Score: terms.Count(c).Sum(x => 1 + Math.Min(x.Value, 4) * 0.25) + (Same(c, kept) ? 100 : 0) + (at == 0 ? 0.01 : 0))).ToList();
            var chosen = new SortedSet<int>();
            var used = 0;
            foreach (var s in scored.OrderByDescending(s => s.Score))
            {
                if (chosen.Count == MaxPassages || s.Score <= 0.01 && chosen.Count > 0) break;
                if (used + chunks[s.At].Length > budget) continue;
                chosen.Add(s.At);
                used += chunks[s.At].Length;
            }
            return chosen.Select(i => chunks[i]).ToList();
        }

        static string Clean(string passage) => Regex.Replace((passage ?? "").Replace("\r", ""), @"[ \t]*\n[ \t]*(?:\n[ \t]*)+", "\n\n").Trim();

        static bool Same(string chunk, string passage)
        {
            if (passage.Length < 40) return false;
            var start = AskService.Fold(passage);
            return AskService.Fold(chunk).Contains(start.Substring(0, Math.Min(120, start.Length)));
        }

        static string Wanted(Project project) =>
            string.IsNullOrWhiteSpace(project.Instructions) ? "" : "Lo que pide quien escribe: " + (project.Instructions.Length > 1500 ? project.Instructions.Substring(0, 1500) : project.Instructions).Trim() + "\n\n";

        static async Task ReadAsync(ILlmClient client, string model, Project project, string draft, SourceCard card, CancellationToken ct)
        {
            var prompt = new StringBuilder();
            prompt.Append("Alguien escribe un texto sobre «").Append(project.Name).Append("».\n\n").Append(Wanted(project));
            prompt.Append(draft.Length > 0 ? "Su borrador (puede estar sin terminar):\n\n" + draft.Trim() + "\n\n" : "Todavía no hay borrador.\n\n");
            prompt.Append("Ha guardado como fuente el documento «").Append(card.Source.Name).Append("»").Append(string.IsNullOrWhiteSpace(card.Source.Topic) ? "" : ", para el tema «" + card.Source.Topic.Trim() + "»").Append(". Sus fragmentos, numerados:\n\n");
            for (var i = 0; i < card.Passages.Count; i++) prompt.Append('[').Append(i + 1).Append("] ").Append(card.Passages[i]).Append("\n\n");
            prompt.Append("Lee los fragmentos y responde solo con JSON, exactamente así:\n")
                .Append("{\"aporta\":\"en una o dos frases, qué aporta el documento al texto\",\"datos\":[{\"dato\":\"un dato concreto: fecha, cifra, nombre o hecho\",\"fragmento\":2,\"en_borrador\":false}],")
                .Append("\"contradicciones\":[{\"borrador\":\"lo que dice el borrador\",\"documento\":\"lo que dice el documento\",\"fragmento\":3}]}\n")
                .Append("De 0 a ").Append(MaxFacts).Append(" datos, los que más sirvan para el texto, cada uno con el número del fragmento que lo dice. «en_borrador» es true si el borrador ya lo cuenta. ")
                .Append("Antes de responder, compara cada fecha, cifra y nombre de los fragmentos con lo que dice el borrador del mismo asunto: si no coinciden, aunque el borrador lo diga de forma aproximada ")
                .Append("(«casi trescientos» frente a «180»; «hacia 1700» frente a «1652»), es una contradicción, y va en «contradicciones» además de en «datos» con «en_borrador» false. ")
                .Append("Lo que solo uno de los dos dice no es una contradicción. Si el documento no aporta nada, dilo en «aporta» y deja «datos» vacío. Todo en español.");
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var answer = await client.CompleteAsync(SystemPrompt, prompt.ToString(), model, attempt == 1 ? 0.0 : 0.3, ct).ConfigureAwait(false);
                if (ParseCard(answer, card)) { card.Read = true; return; }
                PlatformServices.Log.Warn("Informe: la ficha de «" + card.Source.Name + "» no es válida (" + (answer ?? "").Length + " caracteres), intento " + attempt);
            }
        }

        /// <summary>Fills the card from the model's answer; false when it is not one. A fact or contradiction with a passage that is not there is dropped.</summary>
        internal static bool ParseCard(string answer, SourceCard card)
        {
            var json = AskService.JsonIn(answer);
            if (json == null) return false;
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || Text(root, "aporta") is not { } gives) return false;
                card.Gives = OneLine(gives);
                card.Facts.Clear();
                card.Contradictions.Clear();
                var dropped = 0;
                if (root.TryGetProperty("datos", out var facts) && facts.ValueKind == JsonValueKind.Array)
                    foreach (var item in facts.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object || Text(item, "dato") is not { } fact || OneLine(fact).Length == 0) continue;
                        var at = Number(item, "fragmento");
                        if (at < 1 || at > card.Passages.Count) { dropped++; continue; }
                        card.Facts.Add((OneLine(fact), at, item.TryGetProperty("en_borrador", out var inDraft) && inDraft.ValueKind == JsonValueKind.True));
                        if (card.Facts.Count == MaxFacts) break;
                    }
                if (root.TryGetProperty("contradicciones", out var against) && against.ValueKind == JsonValueKind.Array)
                    foreach (var item in against.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object || Text(item, "borrador") is not { } said || Text(item, "documento") is not { } says || OneLine(said).Length == 0 || OneLine(says).Length == 0) continue;
                        var at = Number(item, "fragmento");
                        if (at < 1 || at > card.Passages.Count) { dropped++; continue; }
                        card.Contradictions.Add((OneLine(said), OneLine(says), at));
                    }
                if (dropped > 0) PlatformServices.Log.Warn("Informe: " + dropped + " dato(s) de «" + card.Source.Name + "» citaban un fragmento que no existe y se han quitado");
                return true;
            }
            catch (JsonException) { return false; }
        }

        static string Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static int Number(JsonElement item, string name) =>
            !item.TryGetProperty(name, out var value) ? 0 : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString()?.Trim('[', ']', ' '), out n) ? n : 0;

        static string OneLine(string text) => Regex.Replace(text ?? "", @"\s+", " ").Trim();

        static string CardText(SourceCard card)
        {
            var text = new StringBuilder("[").Append(card.Number).Append("] «").Append(card.Source.Name).Append("»: ").Append(card.Gives).Append('\n');
            foreach (var fact in card.Facts) text.Append("- ").Append(fact.Fact).Append(fact.InDraft ? " (ya en el borrador)" : "").Append('\n');
            foreach (var c in card.Contradictions) text.Append("- No coincide con el borrador: el borrador dice «").Append(c.Draft).Append("» y el documento, «").Append(c.Document).Append("».\n");
            return text.ToString();
        }

        static async Task<string> TopicAsync(ILlmClient client, string model, Project project, string topic, List<SourceCard> cards, CancellationToken ct)
        {
            var prompt = new StringBuilder("Alguien escribe un texto sobre «").Append(project.Name).Append("».\n\n").Append(Wanted(project))
                .Append("Estas son las fichas de las fuentes que ha guardado para el tema «").Append(topic).Append("», cada una con su número entre corchetes:\n\n");
            foreach (var card in cards) prompt.Append(CardText(card)).Append('\n');
            prompt.Append("Escribe en español uno o dos párrafos, en Markdown y sin títulos, que cuenten lo que dicen estas fuentes sobre el tema. ")
                .Append("Pon detrás de cada dato el número de su fuente entre corchetes, por ejemplo [").Append(cards[0].Number).Append("]. Usa solo lo que dicen las fichas. Si dos fuentes no coinciden, dilo.");
            return Prose(await client.CompleteAsync(SystemPrompt, prompt.ToString(), model, 0.2, ct).ConfigureAwait(false));
        }

        static async Task<string> SummaryAsync(ILlmClient client, string model, Project project, List<(string Title, string Text)> sections, int budget, CancellationToken ct)
        {
            var prompt = new StringBuilder("Estas son las secciones de un informe de documentación para un texto sobre «").Append(project.Name).Append("». Los números entre corchetes son sus fuentes.\n\n");
            foreach (var (title, text) in sections)
            {
                if (prompt.Length + title.Length + text.Length > budget - 600) break;
                prompt.Append("### ").Append(title).Append("\n\n").Append(text).Append("\n\n");
            }
            prompt.Append("Escribe en español un resumen de 3 a 6 frases con lo más importante, con los números de las fuentes entre corchetes donde corresponda. Solo el texto, sin títulos.");
            return Prose(await client.CompleteAsync(SystemPrompt, prompt.ToString(), model, 0.2, ct).ConfigureAwait(false));
        }

        /// <summary>The model's prose without its thinking, headings or links of its own: the links are the program's.</summary>
        internal static string Prose(string answer)
        {
            var text = Regex.Replace(answer ?? "", @"(?s)<think>.*?</think>", "").Replace("\r\n", "\n");
            text = Regex.Replace(text, @"^\s*```\w*\s*$", "", RegexOptions.Multiline);
            text = Regex.Replace(text, @"^\s{0,3}#{1,6}\s.*$", "", RegexOptions.Multiline);
            text = Regex.Replace(text, @"(?<!\\)\[([^\]\[]+)\]\([^)\s]*\)", "$1");
            return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        }

        /// <summary>[n] and [n, m] as links to those sources; a number with no source is taken out.</summary>
        internal static string Cite(string text, IReadOnlyList<SourceCard> cards)
        {
            return Regex.Replace(text, @"\s?\[(\d+(?:\s*(?:,|;|y|-|–)\s*\d+)*)\]", match =>
            {
                var links = new List<string>();
                var seen = new HashSet<int>();
                foreach (Match number in Regex.Matches(match.Groups[1].Value, @"\d+"))
                {
                    var card = cards.FirstOrDefault(c => c.Number.ToString() == number.Value);
                    if (card == null) { PlatformServices.Log.Warn("Informe: el modelo citó la fuente [" + number.Value + "], que no existe; se quita"); continue; }
                    if (seen.Add(card.Number)) links.Add(Ref(card));
                }
                return links.Count == 0 ? "" : " " + string.Join("", links);
            });
        }

        /// <summary>
        /// Markdown-safe. Brackets as entities, not with a backslash: the notes are shown with formulas on, and \[ … \] is a formula there (TexMath), so «\[1\]»
        /// came out as a block on a line of its own.
        /// </summary>
        static string Escape(string name) => Regex.Replace(name, @"([\\*_`<>])", @"\$1").Replace("[", "&#91;").Replace("]", "&#93;");

        static string NameOf(SourceCard card) => card.Link == null ? Escape(card.Source.Name) : "[" + Escape(card.Source.Name) + "](" + card.Link + ")";

        static string Ref(SourceCard card) => card.Link == null ? "&#91;" + card.Number + "&#93;" : "[&#91;" + card.Number + "&#93;](" + card.Link + ")";

        /// <summary>The sentence of a passage that says most of a fact, as the quote; the passage itself, cut, when none does.</summary>
        internal static string Quote(string passage, string fact)
        {
            var sentences = Regex.Split(OneLine(passage), @"(?<=[.!?…])\s+(?=[\p{Lu}¿¡«""(\d])").Where(s => s.Length > 0).ToList();
            if (sentences.Count == 0) return "";
            var words = Regex.Split(AskService.Fold(fact ?? ""), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 4 || w.Any(char.IsDigit)).Distinct().ToList();
            var best = sentences.Select((s, at) => (Text: s, Score: words.Count(w => AskService.Fold(s).Contains(w)), At: at)).OrderByDescending(s => s.Score).ThenBy(s => s.At).First().Text;
            if (best.Length > QuoteChars)
            {
                var space = best.LastIndexOf(' ', QuoteChars);
                best = best.Substring(0, space > QuoteChars / 2 ? space : QuoteChars).TrimEnd(',', ';', ':') + "…";
            }
            return best;
        }

        static void AppendQuote(StringBuilder text, string quote, string indent = "")
        {
            if (quote.Length > 0) text.Append(indent).Append("> ").Append(Regex.Replace(quote, @"^([#>+\-*]|\d+\.)", @"\$1")).Append('\n');
        }

        internal static string Compose(Project project, List<SourceCard> cards, List<(string Title, string Text, List<SourceCard> Cards)> sections, string summary, List<string> warnings, string model, DateTime at)
        {
            var text = new StringBuilder("---\n");
            text.Append("proyecto: ").Append(OneLine(project.Name)).Append('\n')
                .Append("generado: ").Append(at.ToString("yyyy-MM-dd HH:mm")).Append('\n')
                .Append("modelo: ").Append(OneLine(model)).Append('\n')
                .Append("fuentes: ").Append(cards.Count).Append("\n---\n\n");
            text.Append("# Informe: ").Append(Escape(project.Name)).Append("\n\n")
                .Append("*Hecho con ").Append(cards.Count == 1 ? "la fuente marcada" : "las " + cards.Count + " fuentes marcadas").Append(" con «Sirve». Lo ha escrito un modelo de IA: comprueba cada dato en su fuente.*\n\n");

            if (summary.Length > 0) text.Append("## Resumen\n\n").Append(Cite(summary, cards)).Append("\n\n");

            text.Append("## Por temas\n\n");
            foreach (var (title, prose, inTopic) in sections)
            {
                text.Append("### ").Append(Escape(title)).Append("\n\n");
                if (prose.Length > 0) text.Append(Cite(prose, cards)).Append("\n\n");
                foreach (var card in inTopic)
                {
                    text.Append("- ").Append(Ref(card)).Append(' ').Append(NameOf(card)).Append(card.Gives.Length > 0 ? ": " + card.Gives : "").Append('\n');
                    var quoted = card.Facts.Count > 0 ? Quote(card.Passages[card.Facts[0].Passage - 1], card.Facts[0].Fact) : card.Passages.Count > 0 ? Quote(card.Passages[0], card.Source.Passage) : "";
                    AppendQuote(text, quoted, "  ");
                }
                text.Append('\n');
            }

            var news = cards.SelectMany(c => c.Facts.Where(f => !f.InDraft).Select(f => (Card: c, f.Fact, f.Passage))).ToList();
            text.Append("## Lo que no está en tu borrador\n\n");
            if (news.Count == 0) text.Append(cards.Any(c => c.Read) ? "Nada: lo que aportan las fuentes ya está en el borrador.\n\n" : "No se sabe: el modelo no ha leído ninguna fuente.\n\n");
            foreach (var (card, fact, passage) in news)
            {
                text.Append("- ").Append(fact).Append(' ').Append(Ref(card)).Append('\n');
                AppendQuote(text, Quote(card.Passages[passage - 1], fact), "  ");
            }
            if (news.Count > 0) text.Append('\n');

            var against = cards.SelectMany(c => c.Contradictions.Select(x => (Card: c, x.Draft, x.Document, x.Passage))).ToList();
            text.Append("## Contradicciones\n\n");
            if (against.Count == 0) text.Append(cards.Any(c => c.Read) ? "No se ha encontrado ninguna entre el borrador y las fuentes.\n\n" : "No se sabe: el modelo no ha leído ninguna fuente.\n\n");
            foreach (var (card, said, says, passage) in against)
            {
                text.Append("- **Borrador:** ").Append(said).Append("  \n  **").Append(Escape(card.Source.Name)).Append(":** ").Append(says).Append(' ').Append(Ref(card)).Append('\n');
                AppendQuote(text, Quote(card.Passages[passage - 1], says), "  ");
            }
            if (against.Count > 0) text.Append('\n');

            // A document kept in «Lo central» does not come out again in the topics it is also about, so its passage says which are not empty
            var bare = project.Topics.Where(t => t.Enabled && t.Title.Trim().Length > 0 && !sections.Any(s => string.Equals(s.Title, t.Title.Trim(), StringComparison.OrdinalIgnoreCase)) &&
                new TermSet(t.Terms) is var terms && !cards.Any(c => terms.IsIn(c.Source.Passage ?? ""))).ToList();
            if (bare.Count > 0)
            {
                text.Append("## Temas sin fuentes\n\nNo has marcado ninguna fuente para:\n\n");
                foreach (var topic in bare) text.Append("- ").Append(Escape(topic.Title.Trim())).Append('\n');
                text.Append('\n');
            }

            if (warnings.Count > 0)
            {
                text.Append("## Avisos\n\n");
                foreach (var warning in warnings) text.Append("- ").Append(warning).Append('\n');
                text.Append('\n');
            }

            text.Append("## Fuentes\n\n");
            foreach (var card in cards) text.Append(card.Number).Append(". ").Append(NameOf(card)).Append(" · ").Append(Escape(card.Source.Base)).Append('\n');
            return text.ToString();
        }

        /// <summary>When the last report was made, by the name of its file, which travels with the project; null when there is none.</summary>
        public static DateTime? Last(string projectFolder)
        {
            try
            {
                var folder = Path.Combine(projectFolder, ProjectFolder.ReportsName);
                if (!Directory.Exists(folder)) return null;
                return Directory.EnumerateFiles(folder, "Informe *.md").Select(f => Regex.Match(Path.GetFileName(f), @"^Informe (\d{4}-\d{2}-\d{2} \d{4})"))
                    .Select(m => m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HHmm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var at) ? at : (DateTime?)null).Max();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>A new file each time, named by when it was made; the reports before stay as they are.</summary>
        static string Save(Project project, string report)
        {
            var folder = Path.Combine(project.Folder, ProjectFolder.ReportsName);
            Directory.CreateDirectory(folder);
            var stem = "Informe " + DateTime.Now.ToString("yyyy-MM-dd HHmm");
            var path = Path.Combine(folder, stem + ".md");
            for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, stem + " (" + n + ").md");
            SyncedFile.WriteAllText(path, report);
            return path;
        }
    }
}
