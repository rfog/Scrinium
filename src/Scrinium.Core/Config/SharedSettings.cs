using System.Text.Json;
using System.Text.Json.Serialization;
using Scrinium.Core.Platform;
using Scrinium.Feeds;

namespace Scrinium.Core
{
    /// <summary>
    /// Per-computer part of the sync setup, never shared: where the shared file lives and the folder aliases of this machine
    /// ({Cloud} can be D:\Cloud here and /Users/x/Cloud on the other computer), so the same settings work on both. Keys an app adds for itself
    /// (hotkeys, start at login…) are kept in <see cref="Extra"/> and written back.
    /// </summary>
    internal class MachineSettings
    {
        /// <summary>Folder (inside a synced drive) holding scrinium-shared.json. Empty = settings are not shared.</summary>
        public string SharedFolder { get; set; } = "";

        public Dictionary<string, string> Roots { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Web interface (port, scope, published indexes). Per computer, like everything in this file.</summary>
        public WebSettings Web { get; set; } = new WebSettings();

        /// <summary>When indexing, download the files that are only in the cloud if they are new or changed (they are never removed from the index either way). Per computer.</summary>
        public bool DownloadOnlineFiles { get; set; }

        /// <summary>A full index pass writes the new files by name first and reads their content afterwards, saving in batches (huge or cloud-mounted bases). Per computer.</summary>
        public bool NamesFirst { get; set; }

        /// <summary>The text of the PDF is read with LaminaPDF, and with PdfPig when it cannot (<see cref="Scrinium.Search.Extraction.LaminaText"/>). Experimental: off unless chosen. Per computer.</summary>
        public bool LaminaPdfText { get; set; }

        /// <summary>Bases of this computer only: never written to the shared file, so the other computers do not see them. Each one may have its own name.</summary>
        public List<LocalBase> LocalBases { get; set; } = new List<LocalBase>();

        /// <summary>This computer applies the rules marked «al llegar». The rules and often the Inbox are shared, so with this on everywhere each arrival would be processed once per computer: off unless chosen.</summary>
        public bool RunInboxRules { get; set; }

        /// <summary>The server «Verificar ficheros» asks (<see cref="VerifyServer"/>): the one of the Windows computer whose accepted state rules. Empty = nobody is asked. Its password is in the secret store.</summary>
        public string VerifyServer { get; set; } = "";

        /// <summary>Folders of this computer kept with the same files two by two (FolderSync). Per computer: the paths are this computer's.</summary>
        public List<FolderPair> FolderPairs { get; set; } = new List<FolderPair>();

        /// <summary>Besides reacting to changes, every pair is checked this often (minutes; 0 = only on changes and by hand).</summary>
        public int FolderSyncMinutes { get; set; } = 15;

        /// <summary>A pass of a pair that would send more files than this to the trash stops and waits for a manual sync that accepts them.</summary>
        public int FolderSyncMaxDeletes { get; set; } = FolderSyncOptions.DefaultMaxDeletes;

        /// <summary>Whatever else the file holds (another app's keys, a newer version's): read and written back untouched.</summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement> Extra { get; set; }

        [JsonIgnore]
        public string LoadError { get; set; }

        [JsonIgnore]
        public string SharedFile => string.IsNullOrWhiteSpace(SharedFolder) ? null : Path.Combine(SharedFolder, SharedConfigStore.FileName);

        public const string FileName = "machine.json";

        public static string PathIn(string dataDir) => Path.Combine(dataDir, FileName);

        static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true };

        /// <summary>Reads machine.json from <paramref name="dataDir"/>; a missing or unreadable file gives the defaults (and <see cref="LoadError"/> says why).</summary>
        public static T Load<T>(string dataDir) where T : MachineSettings, new()
        {
            var path = PathIn(dataDir);
            try
            {
                if (File.Exists(path))
                {
                    var loaded = JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T();
                    loaded.Roots = new Dictionary<string, string>(loaded.Roots ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                    loaded.LocalBases = (loaded.LocalBases ?? new List<LocalBase>()).Where(b => b != null && !string.IsNullOrWhiteSpace(b.Path)).ToList();
                    loaded.FolderPairs = (loaded.FolderPairs ?? new List<FolderPair>()).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id)).ToList();
                    return loaded;
                }
            }
            catch (Exception ex)
            {
                PlatformServices.Log.Warn("MachineSettings.Load", ex);
                return new T { LoadError = ex.Message };
            }
            return new T();
        }

        public static MachineSettings Load(string dataDir) => Load<MachineSettings>(dataDir);

        static string DataDir => PlatformServices.Paths.DataDir;

        /// <summary>Reads this computer's machine.json (in the data folder of the app).</summary>
        public static MachineSettings Load() => Load(DataDir);

        public void Save() => Save(DataDir);

        static MachineSettings _current;
        static DateTime _currentStamp;

        /// <summary>Cached copy for code that asks often (index names); re-read only when the file changed.</summary>
        public static MachineSettings Current
        {
            get
            {
                var path = PathIn(DataDir);
                var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (_current == null || stamp != _currentStamp) { _current = Load(); _currentStamp = stamp; }
                return _current;
            }
        }

        /// <summary>Temp name + rename, so a crash never leaves half a file.</summary>
        public void Save(string dataDir)
        {
            Directory.CreateDirectory(dataDir);
            var path = PathIn(dataDir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, GetType(), Options));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }

    /// <summary>The settings two computers have in common, with every path written as {Alias}/sub (see <see cref="ToPortable"/>).</summary>
    internal sealed class SharedSettings
    {
        public int Version { get; set; } = 1;
        public string SavedBy { get; set; } = Environment.MachineName;
        public string SavedAt { get; set; } = "";

        public List<string> Bases { get; set; } = new List<string>();

        /// <summary>
        /// Names chosen for the bases, by their path as written in <see cref="Bases"/>; a base without one is shown by its folder's name. A separate object and
        /// not a list of objects in <see cref="Bases"/>: versions before 2.17 read that list as text and would take the whole file as unreadable, while an unknown
        /// key they keep as it is and write back.
        /// </summary>
        public Dictionary<string, string> BaseNames { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The groups of the tree, in order, with their bases as written in <see cref="Bases"/> (<see cref="BaseGrouping"/>). Apart from
        /// <see cref="Bases"/> for the same reason as <see cref="BaseNames"/>: versions before 3.28 keep this key and go on seeing a plain list.
        /// </summary>
        public List<BaseGroup> BaseGroups { get; set; } = new List<BaseGroup>();

        /// <summary>Bases (as written in <see cref="Bases"/>) whose files may be online-only placeholders of a sync provider and must not be read to be indexed. Null = the file has no such list.</summary>
        public List<string> CloudManagedBases { get; set; }

        public List<string> FavoriteFolders { get; set; } = new List<string>();
        public List<SavedSearch> SavedSearches { get; set; } = new List<SavedSearch>();
        public List<FeedSource> FeedSources { get; set; } = new List<FeedSource>();
        public string FeedProfile { get; set; } = "A4";
        public bool FeedOldestFirst { get; set; } = true;
        public bool FeedAutoReadOnNext { get; set; }
        public string FeedCustomCss { get; set; } = "";
        public string FeedPdfFolder { get; set; } = "";
        public string FeedSummaryFolder { get; set; } = "";
        public string CacheFolder { get; set; } = "";
        public string SummaryPrompt { get; set; }
        public string TranslationPrompt { get; set; }
        public bool SuggestFolders { get; set; } = true;
        public AudioSettings Audio { get; set; } = new AudioSettings();
        public SearchSettings Search { get; set; } = new SearchSettings();
        public RulesSettings Rules { get; set; } = new RulesSettings();
        public OcrSettings Ocr { get; set; } = new OcrSettings();
        public PdfAnnotationSettings PdfAnnotations { get; set; } = new PdfAnnotationSettings();

        /// <summary>Keys this version does not know (a newer version's): kept when the settings are read and written back.</summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement> Extra { get; set; }

        /// <summary>A value kept in <see cref="Extra"/> (a key one platform adds for itself), or the default when there is none.</summary>
        public T GetExtra<T>(string key)
        {
            if (Extra == null || !Extra.TryGetValue(key, out var element)) return default;
            try { return element.Deserialize<T>(); } catch (JsonException) { return default; }
        }

        public void SetExtra<T>(string key, T value)
        {
            Extra ??= new Dictionary<string, JsonElement>();
            if (value == null) Extra.Remove(key);
            else Extra[key] = JsonSerializer.SerializeToElement(value);
        }

        /// <summary>A copy with every local path turned into {Alias}/rest (the longest alias that contains it; paths outside every alias stay absolute). The tools folder is per computer and is left out.</summary>
        public SharedSettings ToPortable(IDictionary<string, string> roots)
        {
            string P(string path) => PathAlias.MakePortable(path, roots);
            var copy = Clone(this);
            copy.Bases = Bases.Select(P).ToList();
            copy.BaseNames = MapNames(BaseNames, Bases, P);
            copy.BaseGroups = BaseGrouping.Clean(BaseGroups, Bases, P);
            copy.FavoriteFolders = FavoriteFolders.Select(P).ToList();
            copy.SavedSearches = SavedSearches.Select(s => new SavedSearch { Name = s.Name, Query = s.Query, Base = P(s.Base), Folder = P(s.Folder), Group = s.Group }).ToList();
            copy.FeedPdfFolder = P(FeedPdfFolder);
            copy.FeedSummaryFolder = P(FeedSummaryFolder);
            copy.CacheFolder = P(CacheFolder);
            copy.Audio.InputFolder = P(Audio.InputFolder);
            copy.Audio.ProcessedFolder = P(Audio.ProcessedFolder);
            copy.Audio.ToolsFolder = "";
            copy.Audio.WhisperModelFile = PortableModel(Audio.WhisperModelFile, roots);
            copy.CloudManagedBases = CloudManagedBases?.Select(P).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            copy.Rules.ArchiveFolder = P(Rules.ArchiveFolder);
            // A Rename rule's destination is a name pattern, not a folder
            foreach (var item in copy.Rules.Items) if (item.Action != "Rename") item.Destination = P(item.Destination);
            return copy;
        }

        /// <summary>The inverse: {Alias}/rest becomes this computer's path. A path with an alias this computer lacks is left as it is (and kept as is on the next write).</summary>
        public SharedSettings Resolve(IDictionary<string, string> roots)
        {
            string R(string path) => PathAlias.Resolve(path, roots);
            var copy = Clone(this);
            copy.Bases = Bases.Select(R).ToList();
            copy.BaseNames = MapNames(BaseNames, Bases, R);
            copy.BaseGroups = BaseGrouping.Clean(BaseGroups, Bases, R);
            copy.FavoriteFolders = FavoriteFolders.Select(R).ToList();
            copy.SavedSearches = SavedSearches.Select(s => new SavedSearch { Name = s.Name, Query = s.Query, Base = R(s.Base), Folder = R(s.Folder), Group = s.Group }).ToList();
            copy.FeedPdfFolder = R(FeedPdfFolder);
            copy.FeedSummaryFolder = R(FeedSummaryFolder);
            copy.CacheFolder = R(CacheFolder);
            copy.Audio.InputFolder = R(Audio.InputFolder);
            copy.Audio.ProcessedFolder = R(Audio.ProcessedFolder);
            copy.CloudManagedBases = CloudManagedBases?.Select(R).ToList();
            copy.Rules.ArchiveFolder = R(Rules.ArchiveFolder);
            foreach (var item in copy.Rules.Items) if (item.Action != "Rename") item.Destination = R(item.Destination);
            return copy;
        }

        /// <summary>The names of the bases still in the list, with their keys converted like the paths; empty names (back to the folder's) are left out.</summary>
        static Dictionary<string, string> MapNames(IDictionary<string, string> names, IEnumerable<string> bases, Func<string, string> convert)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (names == null) return result;
            foreach (var root in bases)
            {
                var name = BaseNaming.Lookup(names, root);
                if (name != null) result[convert(root)] = name;
            }
            return result;
        }

        /// <summary>A model file given as an absolute path is not shared as such (another computer keeps it elsewhere): under an alias it is written with it, otherwise by file name only.</summary>
        static string PortableModel(string model, IDictionary<string, string> roots)
        {
            if (string.IsNullOrWhiteSpace(model)) return model;
            var rootedHere = Path.IsPathRooted(model);
            var rootedAnywhere = rootedHere || System.Text.RegularExpressions.Regex.IsMatch(model, @"^[A-Za-z]:[\\/]|^\\\\");
            if (!rootedAnywhere) return model;
            var portable = rootedHere ? PathAlias.MakePortable(model, roots) : model;
            if (portable.StartsWith("{")) return portable;
            return model.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        }

        /// <summary>Every path of the settings that can carry an alias.</summary>
        internal IEnumerable<string> AllPaths() =>
            Bases.Concat(FavoriteFolders).Concat(SavedSearches.SelectMany(s => new[] { s.Base, s.Folder }))
                .Concat(new[] { CacheFolder, FeedPdfFolder, FeedSummaryFolder, Audio?.InputFolder, Audio?.ProcessedFolder, Rules?.ArchiveFolder })
                .Concat(Rules?.Items.Where(i => i.Action != "Rename").Select(i => i.Destination) ?? Enumerable.Empty<string>());

        static SharedSettings Clone(SharedSettings value)
        {
            var copy = JsonSerializer.Deserialize<SharedSettings>(JsonSerializer.Serialize(value));
            copy.Audio ??= new AudioSettings();
            copy.BaseNames = new Dictionary<string, string>(copy.BaseNames ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            copy.Search ??= new SearchSettings();
            copy.Rules ??= new RulesSettings();
            copy.Ocr ??= new OcrSettings();
            copy.PdfAnnotations ??= new PdfAnnotationSettings();
            return copy;
        }
    }
}
