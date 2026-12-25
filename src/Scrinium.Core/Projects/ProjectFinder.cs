using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core.Platform;
using Scrinium.Search;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;

namespace Scrinium.Core.Projects
{
    /// <summary>A document found for a topic.</summary>
    internal sealed class ProjectHit
    {
        public string FullPath;
        public string FileName;
        public string IndexName;

        /// <summary>The passage with most of the topic in it; "" when only the name matches.</summary>
        public string Passage = "";

        /// <summary>The terms of the topic the document has, the most telling first.</summary>
        public List<string> Terms = new List<string>();

        /// <summary>It has come out only for its meaning: the words of the topic are not in it, or not beside those of the subject.</summary>
        public bool ByMeaning;

        /// <summary>The same document in other places of the bases.</summary>
        public List<string> Copies = new List<string>();
    }

    internal sealed class ProjectTopicHits
    {
        public ProjectTopic Topic;
        public List<ProjectHit> Hits = new List<ProjectHit>();
    }

    internal sealed class ProjectFindings
    {
        public List<ProjectTopicHits> Topics = new List<ProjectTopicHits>();

        /// <summary>What the user should know to judge the result: bases not looked in, indexes left behind…</summary>
        public List<string> Warnings = new List<string>();

        /// <summary>When only what is new since then was looked for.</summary>
        public DateTimeOffset? Since;
        public int NewFiles;
    }

    /// <summary>Looks in the chosen bases for what there is about each topic of a project: by words and, when there is a server to ask, by meaning.</summary>
    internal static class ProjectFinder
    {
        /// <summary>Documents shown per topic.</summary>
        public const int PerTopic = 20;

        /// <summary>Documents shown of those with every idea of the project: they are what it is about.</summary>
        public const int Central = 40;

        /// <summary>Documents per topic that only the search by meaning brings, on top of the others: it always finds something, near or not.</summary>
        public const int MoreByMeaning = 10;

        /// <summary>How far from the closest one of its topic a document may be. Every text is something like every other; the ones that answer are near the best (measured with the
        /// real model: up to 0.058 below it, where the first one says it word for word).</summary>
        internal const double MeaningMargin = 0.06;

        /// <summary>Documents per topic whose text is read to choose those.</summary>
        const int ReadPerTopic = 50;

        /// <summary>The same for the ones with every idea, from each of the two ways of looking for them.</summary>
        const int ReadCentral = 80;

        /// <summary>Words between two ideas for the index to say they are together: about a passage and the one beside it.</summary>
        const int Together = 200;

        static readonly TimeSpan Stale = TimeSpan.FromDays(7);

        /// <summary>The indexes to look in, and what is wrong with the choice.</summary>
        /// <param name="all">Every index of this computer, the Inbox included.</param>
        public static List<IndexDefinition> Scope(Project project, ProjectPlaces places, IReadOnlyList<IndexDefinition> all, Func<IndexDefinition, IndexMetadata> metadata, List<string> warnings)
        {
            var chosen = all.ToList();
            if (project.Bases.Count > 0)
            {
                chosen = all.Where(d => places.Contains(project.Bases, d.BaseRoot)).ToList();
                var missing = project.Bases.Where(b => places.Resolve(b) is not { } local || !all.Any(d => FileOps.SamePath(d.BaseRoot, local))).ToList();
                if (missing.Count > 0) warnings.Add("Sin buscar, porque no están en este equipo: " + string.Join(", ", missing) + ".");
            }
            var ready = new List<IndexDefinition>();
            var without = new List<string>();
            var old = new List<string>();
            foreach (var definition in chosen)
            {
                var data = metadata(definition);
                if (data == null) { without.Add(definition.Name); continue; }
                ready.Add(definition);
                if (DateTimeOffset.UtcNow - data.LastUpdatedUtc > Stale) old.Add(definition.Name + " (" + data.LastUpdatedUtc.ToLocalTime().ToString("dd/MM/yyyy") + ")");
            }
            if (without.Count > 0) warnings.Add("Sin buscar, porque no tienen índice: " + string.Join(", ", without) + ".");
            if (old.Count > 0) warnings.Add("Con el índice atrasado, puede faltar lo más nuevo: " + string.Join(", ", old) + ".");
            return ready;
        }

        /// <summary>
        /// The files of those bases that have arrived on this computer or changed since then, by the dates in their folders: a book copied today keeps the date it was made, which is
        /// the only one the index has. By base, relative and with "/".
        /// </summary>
        internal static Dictionary<SearchTarget, List<string>> NewFiles(IEnumerable<SearchTarget> targets, DateTimeOffset since, List<string> warnings, CancellationToken ct)
        {
            var found = new Dictionary<SearchTarget, List<string>>();
            foreach (var target in targets)
            {
                var files = found[target] = new List<string>();
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
                try
                {
                    foreach (var path in new System.IO.Enumeration.FileSystemEnumerable<string>(target.ResolvedBaseRoot, (ref System.IO.Enumeration.FileSystemEntry e) => e.ToFullPath(), options)
                    {
                        ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) =>
                        {
                            ct.ThrowIfCancellationRequested();
                            return !e.IsDirectory && (e.CreationTimeUtc > since || e.LastWriteTimeUtc > since);
                        },
                        // The folders of a cloud are reparse points too: only a link is left out, which could go round in circles
                        ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0 || new DirectoryInfo(e.ToFullPath()).LinkTarget == null,
                    }) files.Add(Path.GetRelativePath(target.ResolvedBaseRoot, path).Replace('\\', '/'));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { warnings.Add("No se ha podido mirar qué hay nuevo en «" + target.IndexName + "»: " + ex.Message); }
            }
            return found;
        }

        /// <param name="since">Only what has arrived or changed since then and is not yet a source; null = everything.</param>
        public static Task<ProjectFindings> FindAsync(IDocumentIndex index, IReadOnlyList<IndexDefinition> scope, Project project, ProjectPlaces places, Action<string> progress, CancellationToken ct,
            Func<MeaningQuestion, CancellationToken, Task<MeaningAnswer>> byMeaning = null, DateTimeOffset? since = null) =>
            Task.Run(async () =>
            {
                var findings = new ProjectFindings { Since = since };
                var targets = index.Targets(scope);
                Dictionary<SearchTarget, List<string>> news = null;
                HashSet<string> newPaths = null;
                if (since is { } from)
                {
                    progress?.Invoke("Mirando qué ha llegado a las bases desde el último informe…");
                    news = NewFiles(targets, from, findings.Warnings, ct);
                    newPaths = news.SelectMany(n => n.Value.Select(f => Path.GetFullPath(Path.Combine(n.Key.ResolvedBaseRoot, f)))).Where(f => !FileOps.IsSameOrInside(f, project.Folder) && !IsOfTheProgram(f)).ToHashSet(IndexSchema.PathComparer);
                    findings.NewFiles = newPaths.Count;
                    if (newPaths.Count == 0) return findings;
                }
                async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int max)
                {
                    if (news == null) return (await index.SearchAsync(targets, query, max, ct).ConfigureAwait(false)).Hits;
                    var hits = new List<SearchHit>();
                    foreach (var one in news.Where(n => n.Value.Count > 0))
                        hits.AddRange((await index.SearchAsync(new List<SearchTarget> { one.Key }, query, max, ct, null, one.Value).ConfigureAwait(false)).Hits);
                    return hits.OrderByDescending(h => h.Score).Take(max).ToList();
                }
                // Looking for what is new, what is already kept is known
                var discarded = project.Discarded.Concat(since == null ? Enumerable.Empty<string>() : project.Sources.SelectMany(s => (s.Copies ?? new List<string>()).Prepend(s.Path))).Select(places.Resolve).Where(p => p != null).ToHashSet(IndexSchema.PathComparer);
                var texts = new Dictionary<string, List<string>>(IndexSchema.PathComparer); // a document that comes up in several topics is read once
                List<string> PassagesOf(string path) => texts.TryGetValue(path, out var passages) ? passages : texts[path] = Passages(index, path);
                var mine = ProjectText.FilesOf(project.Folder);
                var own = mine.Count;
                // A copy of the draft elsewhere is still the draft
                var drafts = mine.Where(f => index.Extractors.TryGet(Path.GetExtension(f), out _)).Select(f => Identity(Path.GetFileName(f), PassagesOf(f))).ToHashSet();
                // With ideas, what does not talk about the main one is out of the topics too; the subject then only helps to put in order
                var ideas = project.Ideas.Select(i => new TermSet(i)).Where(i => i.Query.Length > 0).ToList();
                var subject = ideas.Count > 0 ? ideas[0] : new TermSet(project.Subject);
                var helpers = new TermSet(ideas.Count == 0 ? new List<string>() : project.Subject.Where(s => !ideas.Any(i => i.IsIn(s))));
                if (subject.Query.Length == 0) findings.Warnings.Add("Sin palabras del asunto: sale todo lo que tenga alguna palabra de un tema, hable o no de lo tuyo.");
                var topics = project.Topics.Where(t => t.Enabled).ToList();
                var several = ideas.Count > 1;
                var questions = (several ? new[] { MeaningServer.QueryFor(project) } : Array.Empty<string>()).Concat(topics.Select(t => MeaningServer.QueryFor(project, t))).ToList();
                var meaning = byMeaning == null || questions.Count == 0 ? null : await AskByMeaning(byMeaning, scope, project, places, questions, newPaths, findings, progress, ct).ConfigureAwait(false);

                bool Wanted(string path) => !FileOps.IsSameOrInside(path, project.Folder) && !discarded.Contains(path) && !IsOfTheProgram(path) && newPaths?.Contains(path) != false;
                var central = new HashSet<string>(); // what is already in «Lo central» leaves its place in the topics to something else
                if (several && targets.Count > 0)
                {
                    progress?.Invoke("Buscando lo que habla de todo a la vez…");
                    var every = string.Join(" AND ", ideas.Select(i => "(" + InTextOrName(i) + ")"));
                    // Together first: in a big archive, thousands of books have every word somewhere. Then anywhere, which also finds an idea that is only in the name
                    var candidates = new List<SearchHit>();
                    foreach (var query in new[] { NearQuery(ideas), every }.Where(q => q != null))
                    {
                        var some = await SearchAsync(query, ReadCentral + own + discarded.Count).ConfigureAwait(false);
                        candidates.AddRange(some.Where(h => Wanted(h.FullPath) && !candidates.Any(c => IndexSchema.PathComparer.Equals(c.FullPath, h.FullPath))).Take(ReadCentral));
                    }
                    var found = RankCentral(candidates, ideas, helpers, drafts, PassagesOf, ct);
                    if (meaning != null) found = Join(found, meaning[0], (name, text) => About.Of(name, text, ideas, helpers)?.Best, 1, scope, project, places, discarded, drafts, PassagesOf, ct);
                    findings.Topics.Add(new ProjectTopicHits { Topic = new ProjectTopic { Title = project.CentralTitle }, Hits = found.Select(h => h.Hit).ToList() });
                    central = found.Select(h => h.Identity).ToHashSet();
                }
                for (var i = 0; i < topics.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke("Buscando «" + topics[i].Title + "» (" + (i + 1) + " de " + topics.Count + ")…");
                    var one = new ProjectTopicHits { Topic = topics[i] };
                    findings.Topics.Add(one);
                    var terms = new TermSet(topics[i].Terms);
                    if (terms.Query.Length == 0 || targets.Count == 0) continue; // a topic without words is not looked for: it is one the user has not finished

                    var found = await SearchAsync(subject.Query.Length == 0 ? terms.Query : "(" + (ideas.Count > 0 ? InTextOrName(subject) : subject.Query) + ") AND (" + terms.Query + ")", ReadPerTopic + own + discarded.Count + central.Count).ConfigureAwait(false);
                    var hits = found.Where(h => Wanted(h.FullPath)).Take(ReadPerTopic + central.Count).ToList();
                    var without = central.Count == 0 ? drafts : drafts.Concat(central).ToHashSet();
                    var byWords = Rank(hits, terms, subject, ideas.Count > 0, helpers, without, PassagesOf, ct);
                    // By meaning nothing asks for the words of a subject, but the main idea has to be somewhere in the document
                    Func<string, List<string>, string> fits = ideas.Count == 0 ? null : (name, text) => subject.IsIn(name) || text.Any(subject.IsIn) ? "" : null;
                    one.Hits = (meaning == null ? byWords : Join(byWords, meaning[several ? i + 1 : i], fits, MeaningMargin, scope, project, places, discarded, without, PassagesOf, ct)).Select(h => h.Hit).ToList();
                }
                var nameOnly = findings.Topics.SelectMany(t => t.Hits).Where(h => h.Passage.Length == 0).Select(h => h.FullPath).Distinct(IndexSchema.PathComparer).Count();
                if (nameOnly > 0) findings.Warnings.Add(nameOnly + (nameOnly == 1 ? " documento sale" : " documentos salen") + " solo por el nombre: no se ha podido leer su texto (¿escaneado?).");
                return findings;
            }, ct);

        /// <summary>What the server finds near each topic, in their order; null when it could not be asked. What it could not look in goes to the warnings.</summary>
        static async Task<List<List<MeaningHit>>> AskByMeaning(Func<MeaningQuestion, CancellationToken, Task<MeaningAnswer>> ask, IReadOnlyList<IndexDefinition> scope, Project project, ProjectPlaces places,
            List<string> questions, HashSet<string> only, ProjectFindings findings, Action<string> progress, CancellationToken ct)
        {
            progress?.Invoke("Buscando por el significado en el servidor…");
            var names = scope.Select(d => places.Name(d.BaseRoot)).ToList();
            var answer = await ask(new MeaningQuestion
            {
                Queries = questions.Take(MeaningQuestion.MaxQueries).ToList(), Bases = names,
                Without = project.Discarded.Prepend(places.Name(project.Folder)).ToList(), Max = only?.Count > MeaningQuestion.MaxOnly ? MeaningQuestion.MaxDocuments : PerTopic + MoreByMeaning,
                Only = only?.Count <= MeaningQuestion.MaxOnly ? only.Select(places.Name).ToList() : null,
            }, ct).ConfigureAwait(false);
            if (answer == null) return null; // whoever asks knows why, and says it
            if (!answer.Ready) { findings.Warnings.Add("Solo por palabras: el servidor no tiene todavía nada preparado por significado (se elige con el botón «Bases…»)."); return null; }
            var without = scope.Where((d, i) => !answer.Covered.Contains(names[i], StringComparer.OrdinalIgnoreCase)).Select(d => d.Name).ToList();
            if (without.Count > 0) findings.Warnings.Add("Solo por palabras, porque el servidor no las tiene por significado (se eligen con el botón «Bases…»): " + string.Join(", ", without) + ".");
            return questions.Select((_, i) => i < answer.Found.Count ? answer.Found[i].Where(h => only == null || places.Resolve(h.Path) is { } path && only.Contains(path)).ToList() : new List<MeaningHit>()).ToList();
        }

        /// <summary>
        /// The two lists in one, by the place each document has in them: what both bring goes first. What only the meaning brings does not need the words of the subject (that
        /// is what it is for), but it has to be near the best of its topic, and nothing the user discarded or wrote.
        /// </summary>
        /// <param name="fits">What else a document needs, by its name and its text: null = it does not have it; otherwise the passage to show, "" for the one the server gives.</param>
        static List<(ProjectHit Hit, string Identity)> Join(List<(ProjectHit Hit, string Identity)> byWords, List<MeaningHit> byMeaning, Func<string, List<string>, string> fits, double margin,
            IReadOnlyList<IndexDefinition> scope, Project project, ProjectPlaces places, HashSet<string> discarded, HashSet<string> drafts, Func<string, List<string>> passagesOf, CancellationToken ct)
        {
            var scores = byWords.Select((h, at) => (h, at)).ToDictionary(x => x.h.Identity, x => (x.h.Hit, Score: 1.0 / (10 + x.at), Words: true));
            var place = 0;
            var counted = new HashSet<string>();
            var closest = byMeaning.Count == 0 ? 0 : byMeaning.Max(h => h.Score);
            foreach (var near in byMeaning.Where(h => h.Score >= closest - margin).OrderByDescending(h => h.Score))
            {
                ct.ThrowIfCancellationRequested();
                if (places.Resolve(near.Path) is not { } path || discarded.Contains(path) || FileOps.IsSameOrInside(path, project.Folder) || IsOfTheProgram(path) || !File.Exists(path)) continue;
                if (scope.FirstOrDefault(d => FileOps.IsSameOrInside(path, d.BaseRoot)) is not { } definition) continue;
                var text = passagesOf(path);
                if (text.Count == 0) text = new List<string> { near.Text };
                var identity = Identity(Path.GetFileName(path), text);
                if (drafts.Contains(identity)) continue;
                var passage = fits == null ? "" : fits(Path.GetFileName(path), text);
                if (passage == null) continue;
                // One without a text here has no identity to compare: by its path
                if (byWords.FirstOrDefault(h => IndexSchema.PathComparer.Equals(h.Hit.FullPath, path)) is { Hit: not null } same) identity = same.Identity;
                var there = scores.TryGetValue(identity, out var known);
                if (there && !IndexSchema.PathComparer.Equals(known.Hit.FullPath, path) && !known.Hit.Copies.Contains(path, IndexSchema.PathComparer)) known.Hit.Copies.Add(path);
                if (!counted.Add(identity)) continue; // another copy of one that has its place
                var score = 1.0 / (10 + place++);
                scores[identity] = there ? (known.Hit, known.Score + score, true)
                    : (new ProjectHit { FullPath = path, FileName = Path.GetFileName(path), IndexName = definition.Name, Passage = (passage.Length > 0 ? passage : near.Text).Trim(), ByMeaning = true }, score, false);
                if (there && known.Hit.Passage.Length == 0) known.Hit.Passage = near.Text.Trim(); // the server could read what this computer cannot
            }
            var more = 0;
            return scores.OrderByDescending(s => s.Value.Score).Where(s => s.Value.Words || more++ < MoreByMeaning).Select(s => (s.Value.Hit, s.Key)).ToList();
        }

        /// <summary>The file or a report of any project: they are not indexed, but an index made before the folder was a project still has them.</summary>
        static bool IsOfTheProgram(string path) =>
            ProjectFolder.IsInReports(path) || ProjectFolder.IsProjectFile(path) && ProjectFolder.IsProject(Path.GetDirectoryName(path));

        /// <summary>The same for two copies of a document, whatever they are called; a text too short to tell them apart (a cover) needs the name too.</summary>
        static string Identity(string name, List<string> passages)
        {
            var text = Regex.Replace(string.Concat(passages), @"[^\p{L}\p{N}]+", ""); // two versions of the same often differ in the spaces
            return text.Length == 0 ? Guid.NewGuid().ToString() : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.Length < 200 ? name + "\n" + text : text)));
        }

        static List<string> Passages(IDocumentIndex index, string path)
        {
            try
            {
                var text = index.TryGetIndexedContent(path);
                if (text == null && IsHere(path)) text = AskService.ReadFile(index, path);
                if (!string.IsNullOrWhiteSpace(text)) return AskService.Chunk(text).ToList();
            }
            catch (Exception ex) { PlatformServices.Log.Warn("Proyecto: no se pudo leer " + path + ": " + ex.Message); }
            return new List<string>();
        }

        /// <summary>False for a file that is only in the cloud: reading it would download it.</summary>
        static bool IsHere(string path)
        {
            const int RecallOnDataAccess = 0x00400000, RecallOnOpen = 0x00040000;
            var file = new FileInfo(path);
            return file.Exists && (file.Attributes & FileAttributes.Offline) == 0 && ((int)file.Attributes & (RecallOnDataAccess | RecallOnOpen)) == 0;
        }

        /// <summary>The index keeps the last word of a name with its extension: «Jules Verne.epub» has no «verne» in it, but «verne.epub».</summary>
        static string InTextOrName(TermSet idea) => idea.Query + string.Concat(idea.Forms.Where(f => !f.Contains(' ')).Select(f => " OR " + IndexSchema.Name + ":" + f + ".*"));

        /// <summary>Two words of different ideas a few lines apart, for the index; null when there are too many ways to say it.</summary>
        static string NearQuery(List<TermSet> ideas)
        {
            IEnumerable<string> ways = new[] { "" };
            foreach (var idea in ideas) ways = ways.SelectMany(w => idea.Forms.Select(f => (w + " " + f).Trim()));
            var all = ways.Take(501).ToList();
            return all.Count > 500 ? null : string.Join(" OR ", all.Select(w => IndexSchema.Content + ":\"" + w + "\"~" + Together));
        }

        /// <summary>How much of a document is about every idea at once.</summary>
        sealed class About
        {
            /// <summary>The passage with most of them, and how much it has.</summary>
            public string Best;
            public double Score;

            /// <summary>The passages with every idea in them or right beside them, and what part of the document they are.</summary>
            public int Passages;
            public double Share;

            static readonly Regex Imprint = new Regex(@"\bisbn\b|deposito legal|depot legal|printed in|impreso en|derechos reservados|rights reserved|droits reserves", RegexOptions.CultureInvariant);

            /// <summary>Null when they are nowhere together. An idea in the name of the document is in all of it: a life of Verne does not say «Verne» in each page.</summary>
            public static About Of(string name, List<string> text, List<TermSet> ideas, TermSet helpers)
            {
                var named = ideas.Select(i => i.IsIn(name)).ToList();
                var counts = text.Select(p => ideas.Select(i => i.Count(p).Values.Sum()).ToList()).ToList();
                About about = null;
                for (var at = 0; at < text.Count; at++)
                {
                    bool Beside(int idea) => at > 0 && counts[at - 1][idea] > 0 || at + 1 < text.Count && counts[at + 1][idea] > 0;
                    var here = counts[at];
                    if (here.All(c => c == 0)) continue;
                    if (Enumerable.Range(0, ideas.Count).Any(i => here[i] == 0 && !named[i] && !Beside(i))) continue;
                    // Of a book on Verne, the passages that count are the ones that name the other idea
                    if (!named.All(n => n) && Enumerable.Range(0, ideas.Count).All(i => named[i] || here[i] == 0)) continue;
                    var score = Enumerable.Range(0, ideas.Count).Sum(i => here[i] > 0 ? 1 + 0.15 * Math.Min(3, here[i] - 1) : named[i] ? 0.7 : 0.4) + 0.15 * helpers.Count(text[at]).Count;
                    about ??= new About { Best = text[at] };
                    // «Printed in Spain», «versión española de…»: every book says that, whatever it is about. Not counted, but not thrown out either
                    if (Imprint.IsMatch(AskService.Fold(text[at]))) continue;
                    about.Passages++;
                    if (score > about.Score) (about.Best, about.Score) = (text[at], score);
                }
                if (about != null) about.Share = (double)about.Passages / text.Count;
                return about ?? (named.All(n => n) ? new About { Best = "" } : null);
            }
        }

        /// <summary>By how much they say of every idea at once, by what part of them it is (an article on it before a thick book that mentions it), and by their best passage.</summary>
        static List<(ProjectHit Hit, string Identity)> RankCentral(List<SearchHit> hits, List<TermSet> ideas, TermSet helpers, HashSet<string> drafts, Func<string, List<string>> passagesOf, CancellationToken ct)
        {
            var found = Different(hits, drafts, passagesOf, ct).Select(c => (Doc: c, About: About.Of(c.Hit.FileName, c.Text, ideas, helpers))).Where(c => c.About != null).ToList();
            var fused = new double[found.Count];
            void By(Func<About, double> measure)
            {
                var values = found.Select(f => measure(f.About)).ToList();
                var places = values.Distinct().OrderByDescending(v => v).Select((v, place) => (v, place)).ToDictionary(x => x.v, x => x.place); // equals share theirs
                for (var i = 0; i < found.Count; i++) fused[i] += 1.0 / (10 + places[values[i]]);
            }
            By(a => a.Passages);
            By(a => a.Share);
            By(a => a.Score);
            return Enumerable.Range(0, found.Count).OrderByDescending(i => fused[i]).Take(Central).Select(i => (new ProjectHit
            {
                FullPath = found[i].Doc.Hit.FullPath, FileName = found[i].Doc.Hit.FileName, IndexName = found[i].Doc.Hit.IndexName, Passage = found[i].About.Best.Trim(), Copies = found[i].Doc.Copies,
                Terms = ideas.SelectMany(idea => idea.Terms.Where((_, t) => idea.Count(found[i].About.Best).ContainsKey(t))).ToList(),
            }, found[i].Doc.Identity)).ToList();
        }

        /// <summary>The documents found with their text, each once with its copies: without the draft, nor what is no longer there.</summary>
        static List<(SearchHit Hit, List<string> Text, List<string> Copies, string Identity)> Different(List<SearchHit> hits, HashSet<string> without, Func<string, List<string>> passagesOf, CancellationToken ct)
        {
            var seen = new Dictionary<string, List<string>>();
            var documents = new List<(SearchHit, List<string>, List<string>, string)>();
            foreach (var hit in hits)
            {
                ct.ThrowIfCancellationRequested();
                var text = passagesOf(hit.FullPath);
                if (text.Count == 0 && !File.Exists(hit.FullPath)) continue; // moved or deleted since it was indexed
                var identity = Identity(hit.FileName, text);
                if (without.Contains(identity)) continue;
                if (seen.TryGetValue(identity, out var copies)) { copies.Add(hit.FullPath); continue; }
                documents.Add((hit, text, seen[identity] = new List<string>(), identity));
            }
            return documents;
        }

        /// <summary>
        /// The index puts first the documents with most of the terms anywhere, which favours the books that have everything. What is wanted has several of them together,
        /// so its best passage counts as much, and more when they tie; a term most of the documents have tells little. Only the passages with the subject in them or right
        /// beside them count: a book that names it three hundred pages away is about something else. The words of the subject weigh as the others do, so «jenever» goes before
        /// «gin», and one word that half of the documents have («gin» in a novel) is not enough by itself.
        /// </summary>
        static List<(ProjectHit Hit, string Identity)> Rank(List<SearchHit> hits, TermSet terms, TermSet subject, bool byName, TermSet helpers, HashSet<string> drafts, Func<string, List<string>> passagesOf, CancellationToken ct)
        {
            var read = new List<(SearchHit Hit, List<(string Text, Dictionary<int, int> Counts, Dictionary<int, int> About)> Passages, List<string> Copies, string Identity)>();
            foreach (var (hit, text, copies, identity) in Different(hits, drafts, passagesOf, ct))
            {
                var named = byName && subject.IsIn(hit.FileName);
                var about = text.Select(subject.Count).ToList();
                var near = text.Select((p, at) => (Text: p, Counts: terms.Count(p), About: about[at], Near: named || subject.Terms.Count == 0 || about[at].Count > 0 || at > 0 && about[at - 1].Count > 0 || at + 1 < about.Count && about[at + 1].Count > 0))
                    .Where(p => p.Near && p.Counts.Count > 0).Select(p => (p.Text, p.Counts, p.About)).ToList();
                // Without a text to look at (a scanned book), its name has to say it
                var kept = near.Count > 0 || subject.Terms.Count == 0 || text.Count == 0 && subject.IsIn(hit.FileName);
                if (kept) read.Add((hit, near, copies, identity));
            }

            var documents = new Dictionary<int, int>(); // term → how many have it
            foreach (var term in read.SelectMany(r => r.Passages.SelectMany(p => p.Counts.Keys).Distinct())) documents[term] = documents.GetValueOrDefault(term) + 1;
            var naming = new Dictionary<int, int>(); // the same for the words of the subject
            foreach (var word in read.SelectMany(r => r.Passages.SelectMany(p => p.About.Keys).Distinct())) naming[word] = naming.GetValueOrDefault(word) + 1;
            double Weight(int term) => Math.Log(1 + (double)read.Count / documents[term]);
            double Times(int count) => 1 + 0.15 * Math.Min(3, count - 1);
            double Score(Dictionary<int, int> counts, Dictionary<int, int> about) => counts.Sum(c => Weight(c.Key) * Times(c.Value)) +
                about.Where(a => !counts.Keys.Any(c => terms.Same(c, subject, a.Key))).Sum(a => Math.Log(1 + (double)read.Count / naming[a.Key]) * Times(a.Value));
            double Help(string passage) => 0.3 * helpers.Count(passage).Count;
            bool Tells(Dictionary<int, int> counts, Dictionary<int, int> about) => subject.Terms.Count == 0 || read.Count < 10 || counts.Count > 1 || documents[counts.Keys.First()] * 2 < read.Count ||
                about.Keys.Any(a => !terms.Same(counts.Keys.First(), subject, a));

            return read.Where(r => r.Passages.Count == 0 || r.Passages.Any(p => Tells(p.Counts, p.About))).Select((r, at) =>
                {
                    var best = r.Passages.Count == 0 ? (Text: "", Score: 0.0) : r.Passages.Select(p => (p.Text, Score: Score(p.Counts, p.About) + Help(p.Text))).MaxBy(p => p.Score);
                    return (ByIndex: at, best.Score, r.Identity, Hit: new ProjectHit
                    {
                        FullPath = r.Hit.FullPath, FileName = r.Hit.FileName, IndexName = r.Hit.IndexName, Passage = best.Text.Trim(), Copies = r.Copies,
                        Terms = r.Passages.SelectMany(p => p.Counts.Keys).Distinct().OrderByDescending(Weight).Select(t => terms.Terms[t]).ToList(),
                    });
                })
                .OrderByDescending(s => s.Score)
                .Select((s, at) => (s.Hit, s.Identity, Fused: 1.0 / (10 + at) + 1.0 / (10 + s.ByIndex)))
                .OrderByDescending(s => s.Fused).Take(PerTopic).Select(s => (s.Hit, s.Identity)).ToList();
        }
    }

    /// <summary>
    /// The terms of a topic, to search and to recognise. Whole words and their plurals, not the first letters as in «Preguntar»: a project goes through hundreds of
    /// documents, and «genever» cut to «genev» would bring everything about Geneva.
    /// </summary>
    internal sealed class TermSet
    {
        public readonly List<string> Terms;
        readonly Dictionary<string, int> _forms = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Regex _any;

        /// <summary>Every way a term may be written, folded.</summary>
        public IEnumerable<string> Forms => _forms.Keys;
        public string Query { get; } = "";

        public TermSet(IEnumerable<string> terms)
        {
            Terms = terms.Where(t => Words(t).Length > 0).ToList();
            if (Terms.Count == 0) return;
            for (var i = 0; i < Terms.Count; i++)
                foreach (var form in FormsOf(Words(Terms[i]))) _forms.TryAdd(form, i);
            Query = string.Join(" OR ", _forms.Keys.Select(f => "\"" + f + "\""));
            _any = new Regex(@"(?<![\p{L}\p{N}])(?:" + string.Join("|", _forms.Keys.OrderByDescending(f => f.Length).Select(f => f.Replace(" ", @"[^\p{L}\p{N}]+"))) + @")(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
        }

        /// <summary>Letters and digits, folded, with one space between words: what the index and the passages are compared with.</summary>
        static string Words(string text) => Regex.Replace(AskService.Fold(text ?? ""), @"[^\p{L}\p{N}]+", " ").Trim();

        static IEnumerable<string> FormsOf(string words)
        {
            yield return words;
            if (words.Length < 4 || !char.IsLetter(words[^1])) yield break;
            if (words[^1] == 's') { yield return words.Substring(0, words.Length - 1); yield break; }
            yield return words + "s";
            if (!"aeiou".Contains(words[^1])) yield return words + "es";
        }

        /// <summary>A passage in pieces, the terms marked. Folding one character at a time keeps the positions, which folding the whole text may not.</summary>
        public List<(string Text, bool Marked)> Mark(string passage)
        {
            var pieces = new List<(string, bool)>();
            if (_any == null) { pieces.Add((passage, false)); return pieces; }
            var folded = string.Concat(passage.Select(c => char.IsSurrogate(c) ? "?" : AskService.Fold(c.ToString()) is { Length: 1 } one ? one : c.ToString()));
            var at = 0;
            foreach (Match match in _any.Matches(folded))
            {
                if (match.Index > at) pieces.Add((passage.Substring(at, match.Index - at), false));
                pieces.Add((passage.Substring(match.Index, match.Length), true));
                at = match.Index + match.Length;
            }
            if (at < passage.Length) pieces.Add((passage.Substring(at), false));
            return pieces;
        }

        /// <summary>Whether a term of these is the same word as one of others.</summary>
        public bool Same(int term, TermSet others, int other) => Words(Terms[term]) == Words(others.Terms[other]);

        public bool IsIn(string text) => _any != null && _any.IsMatch(AskService.Fold(text));

        /// <summary>How many times each term is in a passage.</summary>
        public Dictionary<int, int> Count(string passage)
        {
            var counts = new Dictionary<int, int>();
            if (_any == null) return counts;
            foreach (Match match in _any.Matches(AskService.Fold(passage)))
                if (_forms.TryGetValue(Words(match.Value), out var term)) counts[term] = counts.GetValueOrDefault(term) + 1;
            return counts;
        }
    }
}
