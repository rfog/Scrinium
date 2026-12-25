using System;
using Scrinium.Core.Platform;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ai;
using Scrinium.Search;
using Scrinium.Search.Extraction;

namespace Scrinium.Core
{
    /// <summary>A document whose excerpts were given to the model; its number is the [n] the answer cites.</summary>
    internal sealed class AskSource
    {
        public int Number;
        public string Name;
        public string FullPath;
        public string IndexName;

        /// <summary>An article of the server's reader instead of a file (then <see cref="FullPath"/> is null).</summary>
        public long? EntryId;
        public readonly List<string> Passages = new List<string>();

        public string Label => "[" + Number + "] " + Name;
        public string Preview => Passages.Count == 0 ? "" : Passages[0].Replace("\r", " ").Replace("\n", " ").Trim().Substring(0, Math.Min(160, Passages[0].Trim().Length));
        public override string ToString() => Label;
    }

    /// <summary>What is sent to the model for one question.</summary>
    internal sealed class AskContext
    {
        public string System;
        public string Prompt;
        public List<AskSource> Sources = new List<AskSource>();
        public List<string> Keywords = new List<string>();

        /// <summary>The concepts searched for, each with its synonyms (from the model, or one word each when it could not help).</summary>
        public List<List<string>> Groups = new List<List<string>>();

        /// <summary>True when the model proposed the terms.</summary>
        public bool Expanded;

        /// <summary>Selected files that had no text to ask about.</summary>
        public List<string> Skipped = new List<string>();
        public int DocumentsFound;
    }

    /// <summary>
    /// "Ask your documents": finds the passages of the indexed documents that look most relevant to a question and builds the prompt that
    /// makes the model answer only from them, citing each document by number. Retrieval is the index plus a simple passage ranking; no embeddings.
    /// </summary>
    internal static class AskService
    {
        const int MaxDocuments = 12;
        const int PassageChars = 1000;
        const int MaxPassagesPerDocument = 4;

        static readonly HashSet<string> Stopwords = new HashSet<string>((
            // Spanish, English and French question words and glue; folded (no accents), lower case
            "de la que el en y a los se del las un por con no una su para es al lo como mas pero sus le ya o este si porque esta entre cuando muy sin sobre " +
            "tambien me hasta hay donde quien desde todo nos durante todos uno les ni contra otros ese eso ante ellos e esto mi antes algunos que unos yo otro otras " +
            "otra el tanto esa estos mucho quienes nada muchos cual poco ella estar estas algunas algo nosotros cuales cuanto cuantos cuantas cual " +
            "cuales dime explica explicame resumen resume hablan habla dicen dice segun tengo tienen tiene sido fue son era ser estan esta estoy " +
            "the of and to in is it that for on with as was are be by this at from or an have not but they his her which you were all can will " +
            "what who how why when where does did do about into than then there their them these those been has had its our out also more some such " +
            "le la les un une des du de et en est que qui dans pour pas sur au aux ce ces cette ou par plus avec il elle ils elles nous vous je tu on se sont ete " +
            "comment pourquoi quand quel quelle quels quelles").Split(' '));

        /// <summary>Lower case, no accents.</summary>
        internal static string Fold(string text)
        {
            var decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>The significant words of the question, folded and unique.</summary>
        internal static List<string> Keywords(string question)
        {
            var words = new List<string>();
            var current = new StringBuilder();
            foreach (var c in Fold(question) + " ")
            {
                if (char.IsLetterOrDigit(c)) { current.Append(c); continue; }
                if (current.Length == 0) continue;
                words.Add(current.ToString());
                current.Clear();
            }
            return words.Where(w => (w.Length >= 3 || w.Any(char.IsDigit)) && !Stopwords.Contains(w)).Distinct().Take(10).ToList();
        }

        /// <summary>The root used to match plurals and verb endings without a stemmer: the word minus its last two letters (at least four kept).</summary>
        internal static string Stem(string keyword) => keyword.Length >= 6 ? keyword.Substring(0, keyword.Length - 2) : keyword;

        /// <summary>
        /// Asks the model what to look for: groups of words that mean the same (synonyms and the Spanish, English and French forms), so a question
        /// that says "depósito" still finds the contract that says "fianza". Null when the model fails or answers something unusable.
        /// </summary>
        internal static async Task<List<List<string>>> ExpandAsync(ILlmClient client, string model, string question, CancellationToken ct)
        {
            const string system = "Eres un experto en recuperación de información. Respondes solo con JSON, sin explicaciones.";
            var prompt =
                "Voy a buscar en mis documentos (en español, inglés y francés) la respuesta a esta pregunta:\n\n" + question.Trim() + "\n\n" +
                "Dame las palabras que aparecerían en un documento que la responda, agrupadas por concepto. Cada grupo reúne sinónimos y las formas en español, inglés y francés " +
                "de UN mismo concepto. Usa palabras sueltas en minúsculas (nada de frases), sin palabras vacías, como mucho 6 grupos y 8 palabras por grupo. " +
                "Pon primero los conceptos más específicos. Responde exactamente así: {\"grupos\":[[\"fianza\",\"deposito\",\"garantia\",\"deposit\"],[\"alquiler\",\"arrendamiento\",\"rental\",\"lease\"]]}";
            var answer = await client.CompleteAsync(system, prompt, model, 0.0, ct);
            return ParseGroups(answer);
        }

        /// <summary>The JSON object in a model's answer, without its thinking, code fences or the text around it; null when there is none.</summary>
        internal static string JsonIn(string answer)
        {
            if (string.IsNullOrWhiteSpace(answer)) return null;
            answer = System.Text.RegularExpressions.Regex.Replace(answer, "<think>.*?</think>", "", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var start = answer.IndexOf('{');
            var end = answer.LastIndexOf('}');
            return start < 0 || end <= start ? null : answer.Substring(start, end - start + 1);
        }

        /// <summary>The groups in the model's answer (tolerates code fences, a thinking block and text around the JSON), cleaned; null when there are none.</summary>
        internal static List<List<string>> ParseGroups(string answer)
        {
            var json = JsonIn(answer);
            if (json == null) return null;

            try
            {
                using (var document = System.Text.Json.JsonDocument.Parse(json))
                {
                    var root = document.RootElement;
                    System.Text.Json.JsonElement array;
                    if (!root.TryGetProperty("grupos", out array) && !root.TryGetProperty("groups", out array)) return null;
                    if (array.ValueKind != System.Text.Json.JsonValueKind.Array) return null;

                    var groups = new List<List<string>>();
                    foreach (var element in array.EnumerateArray().Take(6))
                    {
                        if (element.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                        var words = element.EnumerateArray()
                            .Where(w => w.ValueKind == System.Text.Json.JsonValueKind.String)
                            .Select(w => Fold(w.GetString() ?? "").Trim())
                            .Select(w => new string(w.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-').ToArray()).Trim())
                            .Where(w => w.Length >= 2 && w.Length <= 40 && !Stopwords.Contains(w))
                            .Distinct().Take(8).ToList();
                        if (words.Count > 0) groups.Add(words);
                    }
                    return groups.Count > 0 ? groups : null;
                }
            }
            catch (System.Text.Json.JsonException) { return null; }
        }

        /// <summary>One group: any of its words, longer ones as a prefix (plurals and conjugations); several words in a row as a phrase.</summary>
        static string GroupQuery(IEnumerable<string> words) =>
            "(" + string.Join(" OR ", words.Select(w => w.Contains(" ") ? "\"" + w + "\"" : w.Length >= 6 ? Stem(w) + "*" : w)) + ")";

        /// <summary>
        /// Reciprocal rank fusion of the passages found by words and by meaning (k = 60, the usual value): each list adds 1/(60 + its rank). Identical passages (same
        /// document and position) add up. Highest first.
        /// </summary>
        internal static List<(double Score, string Document, int Position, string Text)> Fuse(
            IReadOnlyList<(string Document, int Position, string Text)> byWordsBestFirst, IReadOnlyList<(string Document, int Position, string Text)> byMeaningBestFirst)
        {
            const double K = 60;
            var scores = new Dictionary<string, (double Score, string Document, int Position, string Text)>(StringComparer.OrdinalIgnoreCase);
            void Add(IReadOnlyList<(string Document, int Position, string Text)> list)
            {
                for (var rank = 0; rank < list.Count; rank++)
                {
                    var item = list[rank];
                    var key = item.Document + "\n" + item.Position;
                    scores.TryGetValue(key, out var current);
                    scores[key] = (current.Score + 1 / (K + rank + 1), item.Document, item.Position, current.Text ?? item.Text);
                }
            }
            Add(byWordsBestFirst);
            Add(byMeaningBestFirst);
            return scores.Values.OrderByDescending(s => s.Score).ToList();
        }

        public static async Task<AskContext> BuildAsync(IDocumentIndex index, IReadOnlyList<IndexDefinition> scope, string question, int budgetChars, string language,
            ILlmClient client, string model, Action<string> progress, CancellationToken ct, string folderPrefix = null, IReadOnlyList<SemanticPassage> semantic = null)
        {
            var context = new AskContext { Keywords = Keywords(question) };

            // 1. What to look for: the model's groups of synonyms, or the words of the question when it cannot help
            List<List<string>> groups = null;
            if (client != null)
            {
                progress?.Invoke("Pensando qué buscar…");
                try { groups = await ExpandAsync(client, model, question, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { PlatformServices.Log.Warn("Preguntar: el modelo no pudo proponer términos: " + ex.Message); }
                if (groups == null) PlatformServices.Log.Warn("Preguntar: respuesta de términos no válida; se usan las palabras de la pregunta");
            }
            context.Expanded = groups != null;
            if (groups == null) groups = context.Keywords.Select(k => new List<string> { k }).ToList();
            context.Groups = groups;
            var bySense = semantic ?? Array.Empty<SemanticPassage>();
            if (groups.Count == 0 && bySense.Count == 0) return context;

            // 2. Search: every concept (AND); when that finds too little, any concept (OR) fills in
            progress?.Invoke("Buscando en los índices…");
            var hits = new List<Scrinium.Search.Searching.SearchHit>();
            var totals = 0;
            if (groups.Count > 0)
            {
                var targets = index.Targets(scope);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var queries = new List<string>();
                if (groups.Count > 1) queries.Add(string.Join(" AND ", groups.Select(g => GroupQuery(g))));
                queries.Add(string.Join(" OR ", groups.Select(g => GroupQuery(g))));
                foreach (var query in queries)
                {
                    var result = await index.SearchAsync(targets, query, MaxDocuments, ct, folderPrefix);
                    totals = Math.Max(totals, result.TotalHits);
                    foreach (var hit in result.Hits)
                        if (hits.Count < MaxDocuments && seen.Add(hit.FullPath)) hits.Add(hit);
                    if (hits.Count >= 4) break;
                }
            }
            context.DocumentsFound = Math.Max(totals, hits.Count) + bySense.Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count(k => !hits.Any(h => string.Equals(h.FullPath, k, StringComparison.OrdinalIgnoreCase)));
            if (hits.Count == 0 && bySense.Count == 0) return context;

            // 3. Every passage of every candidate the words found, scored by how many concepts it covers
            var documents = new Dictionary<string, AskSource>(StringComparer.OrdinalIgnoreCase); // by key: the file's path, or «reader:N»
            var byWords = new List<Tuple<double, string, int, string>>(); // score, document, position, text
            var stemGroups = groups.Select(g => g.Select(w => w.Contains(" ") ? w : Stem(w)).ToList()).ToList();
            for (var d = 0; d < hits.Count; d++)
            {
                ct.ThrowIfCancellationRequested();
                var hit = hits[d];
                string text;
                try { text = index.TryGetIndexedContent(hit.FullPath) ?? ReadFile(index, hit.FullPath); }
                catch (Exception ex) { PlatformServices.Log.Warn("Preguntar: no se pudo leer " + hit.FullPath + ": " + ex.Message); continue; }
                if (string.IsNullOrWhiteSpace(text)) continue;
                documents[hit.FullPath] = new AskSource { Name = hit.FileName, FullPath = hit.FullPath, IndexName = hit.IndexName };

                var position = 0;
                foreach (var passage in Chunk(text))
                {
                    var score = Score(Fold(passage), stemGroups);
                    if (score > 0) byWords.Add(Tuple.Create(score + (hits.Count - d) * 0.05, hit.FullPath, position, passage));
                    position++;
                }
            }
            foreach (var passage in bySense)
                if (!documents.ContainsKey(passage.Key))
                    documents[passage.Key] = new AskSource { Name = passage.Title, FullPath = passage.FullPath, IndexName = passage.IndexName ?? "", EntryId = passage.EntryId };

            // 4. Both lists together by reciprocal rank: a passage high in either comes up, one in both comes first. The same cut of the text names a passage
            //    the same way in both (document and position), so they meet
            var fused = Fuse(byWords.OrderByDescending(w => w.Item1).Select(w => (w.Item2, w.Item3, w.Item4)).ToList(), bySense.Select(p => (p.Key, p.Position, p.Text)).ToList());

            // Best passages first, a few per document, until the model's input budget is used
            var chosen = new List<(double Score, string Document, int Position, string Text)>();
            var perDocument = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var used = 0;
            foreach (var item in fused)
            {
                perDocument.TryGetValue(item.Document, out var count);
                if (count >= MaxPassagesPerDocument || used + item.Text.Length > budgetChars) continue;
                perDocument[item.Document] = count + 1;
                used += item.Text.Length;
                chosen.Add(item);
            }

            // Numbered by relevance of the document, passages in reading order
            var number = 0;
            foreach (var group in chosen.GroupBy(c => c.Document, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Max(x => x.Score)))
            {
                var source = documents[group.Key];
                source.Number = ++number;
                foreach (var passage in group.OrderBy(x => x.Position)) source.Passages.Add(passage.Text.Trim());
                context.Sources.Add(source);
            }

            context.System =
                "Eres un asistente que responde preguntas sobre los documentos personales del usuario. Usa EXCLUSIVAMENTE los extractos que se te dan: " +
                "cada documento lleva un número entre corchetes. Cita los documentos que uses con su número, por ejemplo [2], al final de la frase que apoyan. " +
                "Si los extractos no bastan para responder, dilo claramente y no inventes nada. Responde en " + language + ", en Markdown y de forma concisa.";
            context.Prompt = BuildPrompt(question, context.Sources);
            return context;
        }

        /// <summary>
        /// Questions about the selected files, with no search: when their text fits in the model's budget they go in whole; otherwise the passages
        /// that cover the question's concepts best are taken (the model proposes the words, as in a normal question), a few of each file at least.
        /// </summary>
        public static async Task<AskContext> BuildForFilesAsync(IDocumentIndex index, IReadOnlyList<string> files, string question, int budgetChars, string language,
            ILlmClient client, string model, Action<string> progress, CancellationToken ct)
        {
            var context = new AskContext { Keywords = Keywords(question) };
            var docs = new List<Tuple<string, string, List<string>>>(); // path, name, passages in reading order
            var skipped = new List<string>();
            progress?.Invoke("Leyendo los ficheros seleccionados…");
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                string text;
                try { text = await Task.Run(() => index.TryGetIndexedContent(file) ?? ReadFile(index, file), ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { PlatformServices.Log.Warn("Preguntar a la selección: no se pudo leer " + file + ": " + ex.Message); text = null; }
                if (string.IsNullOrWhiteSpace(text)) { skipped.Add(Path.GetFileName(file)); continue; }
                docs.Add(Tuple.Create(file, Path.GetFileName(file), Chunk(text).ToList()));
            }
            context.Skipped = skipped;
            if (docs.Count == 0) return context;

            var total = docs.Sum(d => d.Item3.Sum(p => p.Length));
            var chosen = new List<List<string>>();
            if (total <= budgetChars)
            {
                foreach (var d in docs) chosen.Add(d.Item3);
            }
            else
            {
                List<List<string>> groups = null;
                if (client != null)
                {
                    progress?.Invoke("Pensando qué buscar…");
                    try { groups = await ExpandAsync(client, model, question, ct); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { PlatformServices.Log.Warn("Preguntar a la selección: el modelo no pudo proponer términos: " + ex.Message); }
                }
                context.Expanded = groups != null;
                groups = groups ?? context.Keywords.Select(k => new List<string> { k }).ToList();
                context.Groups = groups;
                var stemGroups = groups.Select(g => g.Select(w => w.Contains(" ") ? w : Stem(w)).ToList()).ToList();

                // Passages by score; every file keeps its opening passages when nothing scores, so none is left out
                var scored = new List<Tuple<double, int, int>>(); // score, doc, passage
                for (var d = 0; d < docs.Count; d++)
                    for (var p = 0; p < docs[d].Item3.Count; p++)
                        scored.Add(Tuple.Create(Score(Fold(docs[d].Item3[p]), stemGroups) + (p == 0 ? 0.01 : 0), d, p));

                var perDoc = Math.Max(MaxPassagesPerDocument, budgetChars / Math.Max(1, docs.Count) / PassageChars + 1);
                var picked = new HashSet<Tuple<int, int>>();
                var used = 0;
                var counts = new int[docs.Count];
                foreach (var s in scored.OrderByDescending(x => x.Item1))
                {
                    var length = docs[s.Item2].Item3[s.Item3].Length;
                    if (counts[s.Item2] >= perDoc || used + length > budgetChars) continue;
                    if (s.Item1 <= 0.01 && counts[s.Item2] > 0) continue; // a passage with no match only to give a file a first one
                    picked.Add(Tuple.Create(s.Item2, s.Item3)); counts[s.Item2]++; used += length;
                }
                for (var d = 0; d < docs.Count; d++)
                    chosen.Add(Enumerable.Range(0, docs[d].Item3.Count).Where(p => picked.Contains(Tuple.Create(d, p))).Select(p => docs[d].Item3[p]).ToList());
            }

            var number = 0;
            for (var d = 0; d < docs.Count; d++)
            {
                if (chosen[d].Count == 0) continue;
                var source = new AskSource { Number = ++number, Name = docs[d].Item2, FullPath = docs[d].Item1, IndexName = "" };
                source.Passages.AddRange(chosen[d].Select(p => p.Trim()));
                context.Sources.Add(source);
            }
            context.System =
                "Eres un asistente que responde preguntas sobre los documentos que el usuario ha elegido. Usa EXCLUSIVAMENTE los extractos que se te dan: " +
                "cada documento lleva un número entre corchetes. Cita los documentos que uses con su número, por ejemplo [2], al final de la frase que apoyan. " +
                "Si los extractos no bastan para responder, dilo claramente y no inventes nada. Responde en " + language + ", en Markdown y de forma concisa.";
            context.Prompt = BuildPrompt(question, context.Sources);
            return context;
        }
        /// <summary>The terms as shown to the user: concepts separated by " · ", synonyms by "/".</summary>
        internal static string DescribeTerms(IEnumerable<List<string>> groups) => string.Join(" · ", groups.Select(g => string.Join("/", g)));

        internal static string BuildPrompt(string question, IEnumerable<AskSource> sources)
        {
            var sb = new StringBuilder();
            sb.Append("Pregunta: ").AppendLine(question.Trim()).AppendLine().AppendLine("Extractos de los documentos:");
            foreach (var source in sources)
            {
                sb.AppendLine().Append(source.Label).AppendLine();
                foreach (var passage in source.Passages) sb.AppendLine("…" + passage.Replace("\r", "") + "…").AppendLine("---");
            }
            return sb.ToString();
        }

        internal static string ReadFile(IDocumentIndex index, string path)
        {
            if (!File.Exists(path) || !index.Extractors.TryGet(Path.GetExtension(path), out var extractor)) return null;
            return extractor.ExtractFile(path);
        }

        /// <summary>Concepts (groups of synonyms) found in the passage, with a small bonus for repeats and for two concepts close together.</summary>
        static double Score(string foldedPassage, List<List<string>> stemGroups)
        {
            double score = 0;
            var first = new List<int>();
            foreach (var group in stemGroups)
            {
                var at = -1;
                var repeats = 0;
                foreach (var stem in group)
                {
                    var found = foldedPassage.IndexOf(stem, StringComparison.Ordinal);
                    if (found < 0) continue;
                    if (at < 0 || found < at) at = found;
                    for (var next = foldedPassage.IndexOf(stem, found + stem.Length, StringComparison.Ordinal); next >= 0 && repeats < 3; next = foldedPassage.IndexOf(stem, next + stem.Length, StringComparison.Ordinal)) repeats++;
                }
                if (at < 0) continue;
                first.Add(at);
                score += 1 + repeats * 0.2;
            }
            if (first.Count >= 2) { first.Sort(); if (first[first.Count - 1] - first[0] < 250) score += 0.5; }
            return score;
        }
        /// <summary>Passages of about <see cref="PassageChars"/> characters, cut at paragraph or word boundaries.</summary>
        internal static IEnumerable<string> Chunk(string text)
        {
            var paragraphs = text.Replace("\r\n", "\n").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
            var current = new StringBuilder();
            foreach (var paragraph in paragraphs.SelectMany(SplitLong))
            {
                if (current.Length > 0 && current.Length + paragraph.Length > PassageChars)
                {
                    yield return current.ToString();
                    current.Clear();
                }
                if (current.Length > 0) current.Append("\n\n");
                current.Append(paragraph.Trim());
            }
            if (current.Length > 0) yield return current.ToString();
        }

        static IEnumerable<string> SplitLong(string paragraph)
        {
            if (paragraph.Length <= PassageChars) { yield return paragraph; yield break; }
            var start = 0;
            while (start < paragraph.Length)
            {
                var end = Math.Min(start + PassageChars, paragraph.Length);
                if (end < paragraph.Length)
                {
                    var space = paragraph.LastIndexOf(' ', end - 1, Math.Min(200, end - start));
                    if (space > start) end = space;
                }
                yield return paragraph.Substring(start, end - start);
                start = end;
            }
        }

        /// <summary>The answer as a note: the question, the answer and the documents it was based on.</summary>
        public static string ToNote(string question, string answer, IEnumerable<AskSource> sources, string model)
        {
            var sb = new StringBuilder();
            sb.AppendLine("---").AppendLine("pregunta: " + question.Replace("\r", " ").Replace("\n", " ").Trim())
              .AppendLine("generado: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm")).AppendLine("modelo: " + model).AppendLine("---").AppendLine();
            sb.AppendLine("# " + question.Trim()).AppendLine().AppendLine(answer.Trim()).AppendLine().AppendLine("## Fuentes").AppendLine();
            foreach (var s in sources) sb.AppendLine("- [" + s.Number + "] " + s.Name + " — `" + s.FullPath + "`");
            return sb.ToString();
        }
    }
}
