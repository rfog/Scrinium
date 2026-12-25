using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scrinium.Feeds;
using Scrinium.Search.Indexing;

namespace Scrinium.Core.Projects
{
    /// <summary>Something to look for: a title for the user and the words that would be in a document about it, in any language.</summary>
    internal sealed class ProjectTopic
    {
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("terms")] public List<string> Terms { get; set; } = new List<string>();
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonExtensionData] public Dictionary<string, JsonElement> Unknown { get; set; }
    }

    /// <summary>
    /// A project: what the user writes about something, with its material and how to document it. It is a folder of the Inbox with this file in
    /// it, so it travels with the folder. What a later version adds to the file, and the aliases this computer does not have, are kept when saving.
    /// </summary>
    internal sealed class Project
    {
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("name")] public string Name { get; set; } = "";

        /// <summary>Where to look, as {Alias}/folder ("{Inbox}" = the Inbox). Empty = everywhere.</summary>
        [JsonPropertyName("bases")] public List<string> Bases { get; set; } = new List<string>();
        [JsonPropertyName("instructions")] public string Instructions { get; set; } = "";

        /// <summary>The words of what the project is about: a document has to have one of them near the words of a topic. Empty = any document with the topic's words.</summary>
        [JsonPropertyName("subject")] public List<string> Subject { get; set; } = new List<string>();

        /// <summary>
        /// The ideas a document must have all of to be about the project itself, each with its words in any language, the main one first ([["Verne"], ["España", "Spain"]]).
        /// Two or more give the group «Lo central»; the first is asked of everything else that comes out. Empty = the subject decides.
        /// </summary>
        [JsonPropertyName("ideas")] public List<List<string>> Ideas { get; set; } = new List<List<string>>();

        /// <summary>Every word that names what the project is about.</summary>
        [JsonIgnore] public IEnumerable<string> Words => Ideas.SelectMany(i => i).Concat(Subject);

        /// <summary>The heading of the documents with every idea; null when the project does not ask for several.</summary>
        [JsonIgnore] public string CentralTitle => Ideas.Count > 1 ? CentralName + ": " + string.Join(" + ", Ideas.Select(i => i[0])) : null;
        public const string CentralName = "Lo central";

        /// <summary>Look by meaning too, where there is a server to ask.</summary>
        [JsonPropertyName("meaning")] public bool Meaning { get; set; } = true;
        [JsonPropertyName("topics")] public List<ProjectTopic> Topics { get; set; } = new List<ProjectTopic>();

        /// <summary>Documents the user does not want to see again in this project, as {Alias}/path.</summary>
        [JsonPropertyName("discarded")] public List<string> Discarded { get; set; } = new List<string>();

        /// <summary>Documents the user has kept as sources; they are in the note too (<see cref="ProjectNote"/>).</summary>
        [JsonPropertyName("sources")] public List<ProjectSource> Sources { get; set; } = new List<ProjectSource>();
        [JsonExtensionData] public Dictionary<string, JsonElement> Unknown { get; set; }

        [JsonIgnore] public string Folder { get; private set; }
        [JsonIgnore] public string FilePath => Path.Combine(Folder, ProjectFolder.FileName);
        string _onDisk;

        /// <summary>Where the new ones go.</summary>
        public static string HomeIn(string inbox) => Path.Combine(inbox, "Proyectos");

        public static Project Load(string folder)
        {
            var path = Path.Combine(folder, ProjectFolder.FileName);
            var text = SyncedFile.ReadAllText(path) ?? throw new FileNotFoundException("La carpeta no es un proyecto: falta " + ProjectFolder.FileName + ".", path);
            Project project;
            try { project = JsonSerializer.Deserialize<Project>(text, Json) ?? throw new JsonException("vacío"); }
            catch (JsonException ex) { throw new InvalidDataException("El fichero del proyecto está dañado (" + path + "): " + ex.Message, ex); }
            project.Bases ??= new List<string>();
            project.Discarded ??= new List<string>();
            project.Subject ??= new List<string>();
            project.Ideas = (project.Ideas ?? new List<List<string>>()).Select(i => ProjectTopics.CleanTerms(i ?? new List<string>())).Where(i => i.Count > 0).ToList();
            project.Sources = (project.Sources ?? new List<ProjectSource>()).Where(s => !string.IsNullOrEmpty(s?.Path)).ToList();
            project.Topics = (project.Topics ?? new List<ProjectTopic>()).Where(t => t != null).ToList();
            foreach (var topic in project.Topics) { topic.Title ??= ""; topic.Terms ??= new List<string>(); }
            project.Instructions ??= "";
            project.Folder = folder;
            project._onDisk = text;
            return project;
        }

        /// <summary>Makes a project of a folder, which may have things in it already.</summary>
        public static Project Create(string folder)
        {
            if (ProjectFolder.IsProject(folder)) return Load(folder);
            Directory.CreateDirectory(folder);
            var project = new Project { Folder = folder, Name = Path.GetFileName(folder.TrimEnd('\\', '/')) };
            project.Save();
            return project;
        }

        public void Save()
        {
            var text = JsonSerializer.Serialize(this, Json);
            if (text == _onDisk) return;
            SyncedFile.WriteAllText(FilePath, text);
            _onDisk = text;
        }

        /// <summary>Whether another computer has changed the file since this was read or saved.</summary>
        public bool ChangedOutside()
        {
            try { return SyncedFile.ReadAllText(FilePath) is { } text && text != _onDisk; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>The names the paths of a project are written with: this computer's aliases, and the Inbox by its own, which the computers may have in different places.</summary>
    internal sealed class ProjectPlaces
    {
        readonly Dictionary<string, string> _roots;

        public ProjectPlaces(IDictionary<string, string> roots, string inbox)
        {
            _roots = (roots ?? new Dictionary<string, string>()).Where(r => !string.Equals(r.Key, "Inbox", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(inbox)) _roots["Inbox"] = inbox;
        }

        public string Name(string path) => PathAlias.MakePortable(path, _roots);

        /// <summary>Null when this computer does not have it.</summary>
        public string Resolve(string name)
        {
            try { return string.IsNullOrWhiteSpace(name) || PathAlias.MissingAlias(name, _roots) != null ? null : PathAlias.Resolve(name, _roots); }
            catch (InvalidDataException) { return null; }
        }

        public bool Contains(IEnumerable<string> names, string path) => names.Any(n => Resolve(n) is { } local && FileOps.SamePath(local, path));
    }
}
