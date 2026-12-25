using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;
using Scrinium.Core.Platform;
using Scrinium.Search.Indexing;

namespace Scrinium.Core.Projects
{
    /// <summary>What a project says, file by file.</summary>
    internal sealed class ProjectText
    {
        public readonly List<(string Name, string Text)> Files = new List<(string, string)>();

        /// <summary>Files nothing could be read of (a scanned PDF, a format with no text).</summary>
        public readonly List<string> WithoutText = new List<string>();

        /// <summary>The user's files, without what the program writes there.</summary>
        public static List<string> FilesOf(string folder)
        {
            var files = new List<string>();
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
                if (!ProjectFolder.IsProjectFile(file) && !ProjectFolder.IsInReports(file)) files.Add(file);
            files.Sort(StringComparer.CurrentCultureIgnoreCase);
            return files;
        }

        public static ProjectText Read(IDocumentIndex index, string folder, CancellationToken ct)
        {
            var result = new ProjectText();
            foreach (var file in FilesOf(folder))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetRelativePath(folder, file);
                if (!index.Extractors.TryGet(Path.GetExtension(file), out _)) continue; // pictures, sound: not meant to be read
                string text = null;
                try { text = index.TryGetIndexedContent(file) is { Length: > 0 } indexed ? indexed : AskService.ReadFile(index, file); }
                catch (Exception ex) when (ex is not OperationCanceledException) { PlatformServices.Log.Warn("Proyecto: no se pudo leer " + file + ": " + ex.Message); }
                if (string.IsNullOrWhiteSpace(text)) result.WithoutText.Add(name); else result.Files.Add((name, text.Trim()));
            }
            return result;
        }

        /// <summary>
        /// The text in parts of <paramref name="partChars"/>, <paramref name="maxParts"/> at most. When it does not all fit, the long files give way: a draft goes in whole
        /// and a book in the material, only as far as its share goes.
        /// </summary>
        public List<string> Parts(int partChars, int maxParts, out bool cut)
        {
            var left = (long)partChars * maxParts;
            var share = new Dictionary<string, int>();
            var waiting = Files.Count;
            foreach (var file in Files.OrderBy(f => f.Text.Length))
            {
                var part = (int)Math.Min(file.Text.Length, Math.Max(0, left / waiting-- - file.Name.Length - 10));
                share[file.Name] = part;
                left -= part + file.Name.Length + 10;
            }
            cut = Files.Any(f => share[f.Name] < f.Text.Length);

            var whole = new StringBuilder();
            foreach (var file in Files)
                if (share[file.Name] > 0) whole.Append("### ").Append(file.Name).Append("\n\n").Append(file.Text, 0, share[file.Name]).Append("\n\n");
            var parts = new List<string>();
            for (var at = 0; at < whole.Length && parts.Count < maxParts; at += partChars) parts.Add(whole.ToString(at, Math.Min(partChars, whole.Length - at)));
            return parts;
        }
    }

    /// <summary>Asks the model what a project is about.</summary>
    internal static class ProjectTopics
    {
        const int MaxParts = 5;
        const int MaxTopics = 12;
        const int MaxTerms = 16;
        const int MaxIdeas = 3;
        const string SystemPrompt = "Eres un documentalista. Preparas búsquedas en un archivo personal de documentos. Respondes solo con JSON, sin explicaciones.";

        const string Rules =
            "Primero, el asunto: de 4 a 14 términos que nombran aquello de lo que trata el texto entero, lo que tiene de único. Un documento que no tenga ninguno de ellos no interesa, así que " +
            "pon el nombre de la cosa en todos los idiomas y grafías en que se escriba, y los nombres propios (lugares, personas, marcas) que solo aparecen hablando de ella. Nada más general, ni una palabra que sea también otra cosa (un nombre de persona, una ciudad, otro producto más corriente): en un " +
            "texto sobre los azulejos de Talavera, sí «azulejo», «azulejería», «glazed tiles» y «Talavera de la Reina»; no «cerámica», «España» ni «siglo XVI».\n" +
            "Después, da de 5 a 10 temas distintos, cada uno sobre un aspecto concreto, y cubre todo el texto. De cada uno, un título corto en español y de 6 a 14 términos de búsqueda: las palabras " +
            "que aparecerían en un documento que trate de ese tema, con sus sinónimos y sus formas en español, inglés y francés, y además en el idioma propio del asunto si es otro.\n" +
            "Cada término, del asunto o de un tema, se busca por separado, así que tiene que bastar él solo para reconocer el tema: sirven los nombres propios (personas, lugares, marcas, obras), las palabras " +
            "especializadas y las expresiones de 2 a 4 palabras («molino de viento», «windmill»). No pongas palabras corrientes sueltas (ciudad, historia, guerra, puerto), ni siglos o años, ni palabras que " +
            "signifiquen también otra cosa muy distinta.\n" +
            "Por último, las ideas: si el texto trata de la relación entre dos o tres cosas distintas (Cervantes y Argel; el vino y la religión), da una lista por cada una, la principal primero, con todas las palabras " +
            "que la nombran, una a una y con sus adjetivos y gentilicios, en español, inglés, francés y su idioma propio (de una persona, el apellido solo): [[\"Cervantes\"],[\"Argel\",\"argelino\",\"argelina\",\"Algiers\",\"Algerian\",\"Alger\",\"algérien\",\"algérienne\"]]. Aquí sí " +
            "valen palabras corrientes, porque un documento tendrá que tener alguna de cada lista. Cosas concretas, no aspectos («viajes», «influencia», «novelas» no son ideas). Casi siempre son dos: una tercera, solo si también está en todo el texto, no por salir en una parte. Si el texto trata de una sola cosa, una lista vacía.\n" +
            "Responde exactamente así: {\"asunto\":[\"azulejo\",\"azulejos de Talavera\",\"glazed tiles\"],\"temas\":[{\"titulo\":\"Origen del azulejo\",\"terminos\":[\"azulejo\",\"azulejería\",\"tile-making\",\"glazed tiles\",\"faïence\"]}],\"ideas\":[]}";

        /// <returns>The topics, the words of the subject and the ideas that have to be together (none if the model gives none), and whether some file was too long to go in whole.</returns>
        public static async Task<(List<ProjectTopic> Topics, List<string> Subject, List<List<string>> Ideas, bool Cut)> ProposeAsync(ILlmClient client, string model, ProjectText text, string instructions, Action<string> progress, CancellationToken ct)
        {
            var wanted = string.IsNullOrWhiteSpace(instructions) ? "" : "Lo que pide quien lo escribe: " + (instructions.Length > 2000 ? instructions.Substring(0, 2000) : instructions).Trim() + "\n\n";
            var parts = text.Parts(Math.Max(3000, Math.Min(client.MaxInputChars, 60000) - 3500 - wanted.Length), MaxParts, out var cut);
            if (parts.Count == 0) throw new InvalidOperationException("La carpeta del proyecto no tiene ningún texto que leer.");

            var found = new List<(List<ProjectTopic> Topics, List<string> Subject, List<List<string>> Ideas)>();
            for (var i = 0; i < parts.Count; i++)
            {
                progress?.Invoke(parts.Count == 1 ? "El modelo está leyendo el proyecto…" : "El modelo está leyendo el proyecto: parte " + (i + 1) + " de " + parts.Count + "…");
                found.Add(await AskAsync(client, model, "Alguien está escribiendo el texto que va debajo y quiere encontrar en sus documentos todo lo relacionado.\n\n" + wanted + Rules + "\n\nEl texto:\n\n" + parts[i], ct).ConfigureAwait(false));
            }
            if (found.Count == 1) return (found[0].Topics, found[0].Subject, found[0].Ideas, cut);

            progress?.Invoke("El modelo está juntando los temas…");
            var all = JsonSerializer.Serialize(new { asunto = found.SelectMany(f => f.Subject).Distinct(), temas = found.SelectMany(f => f.Topics).Select(t => new { titulo = t.Title, terminos = t.Terms }), ideas = found.SelectMany(f => f.Ideas) },
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var joined = await AskAsync(client, model, "Estos temas salen de leer por partes un mismo proyecto, y varios se repiten. Junta los que sean el mismo, con los términos de todos, y quédate con los más importantes.\n\n" +
                wanted + Rules + "\n\nLos temas:\n\n" + all, ct).ConfigureAwait(false);
            return (joined.Topics, joined.Subject, joined.Ideas, cut);
        }

        static async Task<(List<ProjectTopic> Topics, List<string> Subject, List<List<string>> Ideas)> AskAsync(ILlmClient client, string model, string prompt, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                var answer = await client.CompleteAsync(SystemPrompt, prompt, model, attempt == 1 ? 0.0 : 0.3, ct).ConfigureAwait(false);
                if (Parse(answer) is { } topics) return (topics, ParseSubject(answer), ParseIdeas(answer));
                PlatformServices.Log.Warn("Proyecto: respuesta de temas no válida (" + (answer ?? "").Length + " caracteres), intento " + attempt);
                if (attempt == 2) throw new LlmException("El modelo no ha respondido con una lista de temas. Prueba otra vez o elige otro modelo en Configuración › IA.");
            }
        }

        /// <summary>The topics in a model's answer, cleaned; null when there are none.</summary>
        internal static List<ProjectTopic> Parse(string answer)
        {
            var json = AskService.JsonIn(answer);
            if (json == null) return null;
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
                if (!document.RootElement.TryGetProperty("temas", out var array) && !document.RootElement.TryGetProperty("topics", out array) || array.ValueKind != JsonValueKind.Array) return null;
                var topics = new List<ProjectTopic>();
                foreach (var item in array.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var title = Text(item, "titulo") ?? Text(item, "título") ?? Text(item, "title");
                    if (!item.TryGetProperty("terminos", out var terms) && !item.TryGetProperty("términos", out terms) && !item.TryGetProperty("terms", out terms) || terms.ValueKind != JsonValueKind.Array) continue;
                    var words = CleanTerms(terms.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()));
                    if (string.IsNullOrWhiteSpace(title) || words.Count == 0 || topics.Any(t => Same(t.Title, title))) continue;
                    topics.Add(new ProjectTopic { Title = title.Trim(), Terms = words });
                    if (topics.Count == MaxTopics) break;
                }
                return topics.Count > 0 ? topics : null;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>The words of the subject in an answer that <see cref="Parse"/> takes; none if it gives none.</summary>
        internal static List<string> ParseSubject(string answer)
        {
            using var document = JsonDocument.Parse(AskService.JsonIn(answer), new JsonDocumentOptions { AllowTrailingCommas = true });
            if (!document.RootElement.TryGetProperty("asunto", out var array) && !document.RootElement.TryGetProperty("subject", out array) || array.ValueKind != JsonValueKind.Array) return new List<string>();
            return CleanTerms(array.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()));
        }

        /// <summary>The ideas that have to be together in an answer that <see cref="Parse"/> takes; none if there are not at least two, since one is only a subject.</summary>
        internal static List<List<string>> ParseIdeas(string answer)
        {
            using var document = JsonDocument.Parse(AskService.JsonIn(answer), new JsonDocumentOptions { AllowTrailingCommas = true });
            if (!document.RootElement.TryGetProperty("ideas", out var array) || array.ValueKind != JsonValueKind.Array) return new List<List<string>>();
            var ideas = array.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Array)
                .Select(i => CleanTerms(i.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()))).Where(i => i.Count > 0).Take(MaxIdeas).ToList();
            return ideas.Count > 1 ? ideas : new List<List<string>>();
        }

        /// <summary>The ideas as typed: one per line, its words separated by commas.</summary>
        internal static List<List<string>> IdeasIn(string typed) =>
            (typed ?? "").Split('\n').Select(line => CleanTerms(line.Split(',', ';'))).Where(i => i.Count > 0).ToList();

        static string Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static bool Same(string a, string b) => AskService.Fold(a ?? "").Trim() == AskService.Fold(b ?? "").Trim();

        /// <summary>Terms as typed or as the model gave them: without repeats, quotes or what is too short or long to be one.</summary>
        internal static List<string> CleanTerms(IEnumerable<string> terms)
        {
            var clean = new List<string>();
            foreach (var term in terms)
            {
                var one = string.Join(" ", (term ?? "").Split(new[] { ' ', '\t', '\r', '\n', '"', '«', '»', '*' }, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', ',', ';', '.');
                if (one.Length < 2 || one.Length > 60 || !one.Any(char.IsLetterOrDigit) || clean.Any(c => Same(c, one))) continue;
                clean.Add(one);
                if (clean.Count == MaxTerms) break;
            }
            return clean;
        }

        /// <summary>
        /// Adds the new topics behind the ones there are, which the user may have corrected: one with the same title, or with most of its words in another, is left out.
        /// Returns how many were added.
        /// </summary>
        public static int Merge(List<ProjectTopic> current, IEnumerable<ProjectTopic> proposed)
        {
            var added = 0;
            foreach (var topic in proposed)
            {
                if (current.Any(c => Same(c.Title, topic.Title) || topic.Terms.Count(t => c.Terms.Any(o => Same(o, t))) * 2 > topic.Terms.Count)) continue;
                current.Add(topic);
                added++;
            }
            return added;
        }
    }
}
