using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Search.Indexing;

namespace Scrinium.Core.Projects
{
    /// <summary>A document as a project keeps it, found or chosen: paths as {Alias}/path.</summary>
    internal sealed class ProjectSource
    {
        [JsonPropertyName("path")] public string Path { get; set; } = "";
        [JsonPropertyName("base")] public string Base { get; set; } = "";
        [JsonPropertyName("topic")] public string Topic { get; set; } = "";
        [JsonPropertyName("passage")] public string Passage { get; set; } = "";
        [JsonPropertyName("terms")] public List<string> Terms { get; set; } = new List<string>();

        [JsonPropertyName("byMeaning"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ByMeaning { get; set; }

        /// <summary>The same document in other places.</summary>
        [JsonPropertyName("copies")] public List<string> Copies { get; set; } = new List<string>();

        [JsonIgnore] public string Name => Path.Substring(Path.LastIndexOf('/') + 1);

        public static ProjectSource Of(ProjectHit hit, string topic, ProjectPlaces places) => new ProjectSource
        {
            Path = places.Name(hit.FullPath), Base = hit.IndexName, Topic = topic, Passage = hit.Passage, Terms = hit.Terms.ToList(), ByMeaning = hit.ByMeaning, Copies = hit.Copies.Select(places.Name).ToList(),
        };
    }

    /// <summary>
    /// The last search of a project, kept beside it so that it is there the next time. A file of its own: it is large, it is written whole each time, and losing it costs
    /// only another search. Its name makes the indexer skip it (<see cref="ProjectFolder.IsProjectFile"/>).
    /// </summary>
    internal sealed class ProjectResults
    {
        public const string FileName = "scrinium-proyecto-resultados.json";
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        [JsonPropertyName("at")] public DateTimeOffset At { get; set; }

        /// <summary>When only what was new since then was looked for.</summary>
        [JsonPropertyName("since"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? Since { get; set; }

        /// <summary>The topics looked for, also the ones with nothing.</summary>
        [JsonPropertyName("topics")] public List<string> Topics { get; set; } = new List<string>();
        [JsonPropertyName("documents")] public List<ProjectSource> Documents { get; set; } = new List<ProjectSource>();
        [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = new List<string>();

        public static void Save(string folder, ProjectFindings findings, IEnumerable<string> warnings, ProjectPlaces places) =>
            SyncedFile.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(new ProjectResults
            {
                At = DateTimeOffset.Now, Since = findings.Since, Topics = findings.Topics.Select(t => t.Topic.Title).ToList(), Warnings = warnings.ToList(),
                Documents = findings.Topics.SelectMany(t => t.Hits.Select(h => ProjectSource.Of(h, t.Topic.Title, places))).ToList(),
            }, Json));

        /// <summary>The last search without what has been discarded since; null when there is none that can be read.</summary>
        public static (ProjectResults Saved, ProjectFindings Findings)? Load(Project project, ProjectPlaces places)
        {
            try
            {
                if (SyncedFile.ReadAllText(Path.Combine(project.Folder, FileName)) is not { } text || JsonSerializer.Deserialize<ProjectResults>(text, Json) is not { } saved) return null;
                var discarded = project.Discarded.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var findings = new ProjectFindings { Since = saved.Since, Warnings = saved.Warnings ?? new List<string>() };
                foreach (var title in saved.Topics)
                    findings.Topics.Add(new ProjectTopicHits
                    {
                        Topic = new ProjectTopic { Title = title ?? "" },
                        Hits = saved.Documents.Where(d => d.Topic == title && !discarded.Contains(d.Path) && places.Resolve(d.Path) != null).Select(d => new ProjectHit
                        {
                            FullPath = places.Resolve(d.Path), FileName = d.Name, IndexName = d.Base, Passage = d.Passage ?? "", Terms = d.Terms ?? new List<string>(), ByMeaning = d.ByMeaning,
                            Copies = (d.Copies ?? new List<string>()).Select(places.Resolve).Where(c => c != null).ToList(),
                        }).ToList(),
                    });
                return (saved, findings);
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException || ex is NullReferenceException || ex is ArgumentNullException)
            {
                PlatformServices.Log.Warn("Proyecto: no se pudo leer la última búsqueda de " + project.Folder + ": " + ex.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// The note with the sources the user keeps, in the reports' folder, which is not indexed nor read to propose topics. The user may write in it: a source is added at the
    /// end, and taken out only if it is still as it was written.
    /// </summary>
    internal static class ProjectNote
    {
        public static string PathIn(string folder) => Path.Combine(folder, ProjectFolder.ReportsName, "Fuentes.md");

        static string Entry(ProjectSource source, string link)
        {
            var name = Regex.Replace(source.Name, @"([\\\[\]*_`<>])", @"\$1");
            var entry = new StringBuilder("## ").Append(link == null ? name : "[" + name + "](" + link + ")").Append("\n\n*").Append(source.Base.Replace("*", "")).Append(" · ").Append(source.Topic.Replace("*", "").Trim()).Append("*\n");
            var passage = Regex.Replace((source.Passage ?? "").Replace("\r", ""), @"[ \t]*\n[ \t]*(?:\n[ \t]*)+", "\n\n").Trim();
            if (passage.Length > 0) entry.Append('\n').Append("> ").Append(passage.Replace("\n", "\n> ").Replace("> \n", ">\n")).Append('\n');
            return entry.ToString();
        }

        public static void Add(Project project, ProjectSource source, string link)
        {
            var path = PathIn(project.Folder);
            var text = SyncedFile.ReadAllText(path) ?? "# Fuentes de " + project.Name + "\n";
            var entry = Entry(source, link);
            if (text.Replace("\r\n", "\n").Contains(entry)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            SyncedFile.WriteAllText(path, text.TrimEnd() + "\n\n" + entry);
        }

        /// <returns>False when the entry was not there as it was written: the user has changed it, and it stays.</returns>
        public static bool Remove(Project project, ProjectSource source, string link)
        {
            var path = PathIn(project.Folder);
            if (SyncedFile.ReadAllText(path) is not { } text) return true;
            text = text.Replace("\r\n", "\n");
            var entry = Entry(source, link);
            var at = text.IndexOf(entry, StringComparison.Ordinal);
            // What follows has to be another source or the end: anything else was written under it by the user
            if (at < 0 || text.Substring(at + entry.Length).TrimStart('\n') is { Length: > 0 } rest && !rest.StartsWith("## ", StringComparison.Ordinal)) return false;
            SyncedFile.WriteAllText(path, text.Substring(0, at) + text.Substring(at + entry.Length).TrimStart('\n'));
            return true;
        }
    }
}
