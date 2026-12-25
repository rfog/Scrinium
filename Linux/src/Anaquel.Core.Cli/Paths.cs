using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scrinium.Search;
using Scrinium.Search.Indexing;

namespace Anaquel.Core.Cli
{
    /// <summary>
    /// What the Windows app keeps per computer (machine.json): where the shared settings live and where each folder alias ({Nube}) is on THIS computer.
    /// Same file format, so a machine.json written by hand (or copied and edited) works here.
    /// </summary>
    internal sealed class MachineConfig
    {
        public string SharedFolder { get; set; } = "";
        public Dictionary<string, string> Roots { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool NamesFirst { get; set; }

        /// <summary>Read the text of the PDF with LaminaPDF (same key as <see cref="Scrinium.Core.MachineSettings.LaminaPdfText"/>).</summary>
        public bool LaminaPdfText { get; set; }

        /// <summary>This computer applies the rules marked «al llegar» (<see cref="Scrinium.Core.MachineSettings.RunInboxRules"/>): off unless chosen.</summary>
        public bool RunInboxRules { get; set; }

        /// <summary>Custom Inbox folder of this computer (empty = ~/.scrinium/Inbox).</summary>
        public string Inbox { get; set; } = "";

        /// <summary>Extraction limits chosen in the settings (name -> value; see Commands.ApplyLimits).</summary>
        public Dictionary<string, long> Limits { get; set; } = new Dictionary<string, long>();

        public List<string> ExtraTextExtensions { get; set; } = new List<string>();

        /// <summary>Web interface settings of this computer, same shape as the Windows app's «Web» section (the password hash is kept apart).</summary>
        public WebSettings Web { get; set; } = new WebSettings();

        /// <summary>Bases of this computer only (same key as <see cref="Scrinium.Core.MachineSettings.LocalBases"/>): never in the shared file.</summary>
        public List<LocalBase> LocalBases { get; set; } = new List<LocalBase>();

        public static MachineConfig Load(string dataDir)
        {
            var path = Path.Combine(dataDir, "machine.json");
            try
            {
                if (File.Exists(path))
                {
                    var loaded = JsonSerializer.Deserialize<MachineConfig>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new MachineConfig();
                    loaded.Roots = new Dictionary<string, string>(loaded.Roots ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                    loaded.LocalBases = (loaded.LocalBases ?? new List<LocalBase>()).Where(b => b != null && !string.IsNullOrWhiteSpace(b.Path)).ToList();
                    return loaded;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("machine.json: " + ex.Message); }
            return new MachineConfig();
        }
    }

    /// <summary>Where this computer keeps things, and the list of bases it indexes.</summary>
    internal sealed class Env
    {
        public string DataDir { get; }
        public string StoreDir { get; set; }
        public MachineConfig Machine { get; }

        public Env(string dataOverride, string storeOverride)
        {
            // SCRINIUM_DATA like the Windows app; otherwise the user data folder: %LOCALAPPDATA%\Scrinium there, ~/.local/share/Scrinium on Linux
            DataDir = !string.IsNullOrEmpty(dataOverride) ? dataOverride
                : Environment.GetEnvironmentVariable("SCRINIUM_DATA") is string d && d.Length > 0 ? d
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrinium");
            Machine = MachineConfig.Load(DataDir);
            StoreDir = !string.IsNullOrEmpty(storeOverride) ? storeOverride : Path.Combine(DataDir, "Indexes");
        }

        public string InboxPath =>
            Environment.GetEnvironmentVariable("SCRINIUM_INBOX") is string i && i.Length > 0 ? i
            : !string.IsNullOrWhiteSpace(Machine.Inbox) ? Machine.Inbox
            : DefaultInboxPath;

        // Not under the data folder: rules refuse destinations that overlap it (BlockedRoots)
        public string DefaultInboxPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".scrinium", "Inbox");

        /// <summary>The bases: those of <see cref="ListedBases"/>, then the ones of this computer only (machine.json).</summary>
        public List<string> Bases()
        {
            var list = ListedBases();
            foreach (var local in Machine.LocalBases)
                if (!list.Any(b => BaseNaming.SamePath(b, local.Path))) list.Add(local.Path);
            return list;
        }

        ChangeJournal _journal;

        /// <summary>The changes made from here, for «verify» on every computer that shares the folder.</summary>
        public ChangeJournal Journal => _journal ??= new ChangeJournal(DataDir, () => Machine.SharedFolder, () => Machine.Roots, () => Bases().Append(InboxPath), IsLocalBase);

        public bool IsLocalBase(string root) => Machine.LocalBases.Any(b => BaseNaming.SamePath(b.Path, root));

        /// <summary>How a base is called: its own name (machine.json for a local one; the shared file's, or config.json's, «BaseNames» otherwise), or its folder's.</summary>
        public string BaseName(string root) => BaseNaming.DisplayName(root, BaseNaming.NameOf(root, BaseNames(), Machine.LocalBases));

        /// <summary>The names of the listed bases, with this computer's paths.</summary>
        public Dictionary<string, string> BaseNames()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var file = SharedFileIfAny() ?? Path.Combine(DataDir, "config.json");
                if (!File.Exists(file)) return result;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("BaseNames", out var names) && names.ValueKind == JsonValueKind.Object)
                    foreach (var pair in names.EnumerateObject())
                        if (pair.Value.ValueKind == JsonValueKind.String) result[PathAlias.Resolve(pair.Name, Machine.Roots)] = pair.Value.GetString();
            }
            catch (Exception ex) { Console.Error.WriteLine("No se pudieron leer los nombres de las bases: " + ex.Message); }
            return result;
        }

        /// <summary>The groups of bases, with this computer's paths: the listed ones, and the bases of this computer in theirs (machine.json).</summary>
        public List<BaseGroup> BaseGroups()
        {
            var groups = ListedGroups();
            BaseGrouping.AddLocal(groups, Machine.LocalBases);
            return groups;
        }

        /// <summary>The groups of the shared file, or of config.json when settings are not shared.</summary>
        public List<BaseGroup> ListedGroups()
        {
            var groups = new List<BaseGroup>();
            try
            {
                var file = SharedFileIfAny() ?? Path.Combine(DataDir, "config.json");
                if (File.Exists(file))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.TryGetProperty("BaseGroups", out var listed) && listed.ValueKind == JsonValueKind.Array)
                        groups = listed.Deserialize<List<BaseGroup>>();
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("No se pudieron leer los grupos de bases: " + ex.Message); }
            foreach (var group in groups.Where(g => g?.Bases != null)) group.Bases = group.Bases.Select(b => PathAlias.Resolve(b ?? "", Machine.Roots)).ToList();
            return BaseGrouping.Clean(groups, Bases());
        }

        string SharedFileIfAny()
        {
            if (string.IsNullOrWhiteSpace(Machine.SharedFolder)) return null;
            var shared = Path.Combine(Machine.SharedFolder, "scrinium-shared.json");
            return File.Exists(shared) ? shared : null;
        }

        /// <summary>The bases of the shared file when this computer shares settings and the file exists, otherwise those of config.json (as the app does).</summary>
        public List<string> ListedBases()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(Machine.SharedFolder))
                {
                    var shared = Path.Combine(Machine.SharedFolder, "scrinium-shared.json");
                    if (File.Exists(shared))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(shared));
                        if (doc.RootElement.TryGetProperty("Bases", out var bases) && bases.ValueKind == JsonValueKind.Array)
                            return bases.EnumerateArray().Select(b => PathAlias.Resolve(b.GetString() ?? "", Machine.Roots)).Where(b => b.Length > 0).ToList();
                    }
                }
                var config = Path.Combine(DataDir, "config.json");
                if (File.Exists(config))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(config));
                    if (doc.RootElement.TryGetProperty("Bases", out var bases) && bases.ValueKind == JsonValueKind.Array)
                        return bases.EnumerateArray().Select(b => PathAlias.Resolve(b.GetString() ?? "", Machine.Roots)).Where(b => b.Length > 0).ToList();
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("No se pudieron leer las bases: " + ex.Message); }
            return new List<string>();
        }

        /// <summary>The index of a base: its name, and its portable identity (what names the index folder, with the folder's own name).</summary>
        public IndexDefinition DefinitionFor(string baseRoot)
        {
            return new IndexDefinition
            {
                Name = BaseName(baseRoot),
                BaseRoot = baseRoot,
                PortableId = PathAlias.MakePortable(baseRoot, Machine.Roots),
                NamesFirst = Machine.NamesFirst,
            };
        }

        public IndexDefinition InboxDefinition() => new IndexDefinition { Name = "Inbox", BaseRoot = InboxPath, PortableId = "{Inbox}", NamesFirst = Machine.NamesFirst };

        /// <summary>Inbox + every base, in that order.</summary>
        public List<IndexDefinition> AllDefinitions()
        {
            var list = new List<IndexDefinition> { InboxDefinition() };
            list.AddRange(Bases().Select(DefinitionFor));
            return list;
        }

        // Indexes found in the store whose folder name cannot be derived from this computer's aliases (made elsewhere): searched where they are
        readonly Dictionary<IndexDefinition, string> _pinned = new Dictionary<IndexDefinition, string>();

        public void Pin(IndexDefinition definition, string directory) => _pinned[definition] = directory;

        public string DirectoryFor(IndexDefinition definition) => _pinned.TryGetValue(definition, out var dir) ? dir : IndexLocator.GetIndexDirectory(StoreDir, definition);

        /// <summary>
        /// The definition of an index made on another computer, found by its folder. Its BaseRoot is that computer's path (D:\...), so try the
        /// tails of that path under each local alias until the folder name matches (the hash is the proof); otherwise keep it as it is.
        /// </summary>
        public IndexDefinition ForeignDefinition(IndexMetadata meta, string directory)
        {
            var parts = meta.BaseRoot.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                var tail = string.Join("/", parts.Skip(i));
                foreach (var root in Machine.Roots.Values)
                {
                    var candidate = DefinitionFor(Path.Combine(root, tail));
                    candidate.Name = meta.Name;
                    if (string.Equals(DirectoryFor(candidate), directory, StringComparison.OrdinalIgnoreCase)) return candidate;
                }
            }
            var raw = new IndexDefinition { Name = meta.Name, BaseRoot = meta.BaseRoot, PortableId = meta.BaseRoot };
            Pin(raw, directory);
            return raw;
        }

        public bool HasIndex(IndexDefinition definition) => IndexMetadata.TryLoad(DirectoryFor(definition)) != null;
    }
}

namespace Anaquel.Core.Cli
{
    /// <summary>Where this Linux core keeps its data (the folder chosen with --data, or the default one).</summary>
    internal sealed class LinuxAppPaths : IAppPaths
    {
        public LinuxAppPaths(string dataDir) { DataDir = dataDir; }
        public string DataDir { get; }
        public string TempDir => Path.GetTempPath();
    }
}
