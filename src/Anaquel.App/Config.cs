using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace Anaquel
{
    internal sealed class WindowSettings
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
    }

    /// <summary>A keyboard shortcut used inside the app: modifier flags plus one key, both as System.Windows.Forms.Keys names.</summary>
    internal sealed class KeyChord
    {
        public string Modifiers { get; set; } = "Control, Shift";
        public string Key { get; set; } = "";

        public KeyChord() { }

        public KeyChord(Keys modifiers, Keys key)
        {
            Modifiers = modifiers.ToString();
            Key = key.ToString();
        }

        [JsonIgnore]
        public Keys ModifierKeys => Enum.TryParse(Modifiers, true, out Keys m) ? m & (Keys.Control | Keys.Shift | Keys.Alt) : Keys.None;
        [JsonIgnore]
        public Keys KeyCode => Enum.TryParse(Key, true, out Keys k) ? k : Keys.None;
        [JsonIgnore]
        public bool IsValid => ModifierKeys != Keys.None && KeyCode != Keys.None;

        public override string ToString() => Describe(ModifierKeys, KeyCode);

        public static string Describe(Keys modifiers, Keys key)
        {
            var parts = new List<string>();
            if ((modifiers & Keys.Control) != 0) parts.Add("Ctrl");
            if ((modifiers & Keys.Alt) != 0) parts.Add("Alt");
            if ((modifiers & Keys.Shift) != 0) parts.Add("Mayús");
            if (key != Keys.None) parts.Add(key == Keys.Up ? "Flecha arriba" : key == Keys.Down ? "Flecha abajo" : key == Keys.Left ? "Flecha izquierda" : key == Keys.Right ? "Flecha derecha" : key.ToString());
            return string.Join("+", parts);
        }
    }

    /// <summary>
    /// Shortcuts of move / copy / go. Another program may own a combination system-wide (Windows then never delivers it to
    /// this app), so they are configurable. Named ShortcutKeys because an earlier build stored plain letters under "Shortcuts".
    /// </summary>
    internal sealed class ShortcutKeys
    {
        public KeyChord Move { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.M);
        public KeyChord Copy { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.C);
        public KeyChord Go { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.G);
        public KeyChord Undo { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.Z);
        public KeyChord Quit { get; set; } = new KeyChord(Keys.Control, Keys.Q);
    }








    /// <summary>Local, per-machine settings. Nothing here is synced.</summary>
    /// <summary>The place and size of a window, to open it again the same way.</summary>
    internal sealed class WindowPlace
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
    }

    internal sealed class Config
    {
        /// <summary>Every base, in the tree's order: the shared ones and those of this computer only (<see cref="LocalBases"/>), which the shared file never gets.</summary>
        public List<string> Bases { get; set; } = new List<string>();

        /// <summary>Names chosen for the shared bases (by path); the copy of the shared file's «BaseNames». A base without one shows its folder's name.</summary>
        public Dictionary<string, string> BaseNames { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The groups of the tree, in order, with their bases (those of this computer too); the copy of the shared file's «BaseGroups».</summary>
        public List<BaseGroup> BaseGroups { get; set; } = new List<BaseGroup>();

        /// <summary>The groups left open in the tree of this computer, by name.</summary>
        public List<string> ExpandedGroups { get; set; } = new List<string>();

        /// <summary>The bases of this computer only, with their names. They live in machine.json, so the server and the other tools of this computer see them too.</summary>
        [JsonIgnore]
        public List<LocalBase> LocalBases { get; set; } = new List<LocalBase>();

        public bool IsLocalBase(string root) => LocalBases.Any(b => BaseNaming.SamePath(b.Path, root));

        /// <summary>The bases that go to the shared file.</summary>
        [JsonIgnore]
        public List<string> SharedBases => Bases.Where(b => !IsLocalBase(b)).ToList();

        /// <summary>How the base is called: the name chosen for it, or its folder's.</summary>
        public string BaseName(string root) => BaseNaming.DisplayName(root, BaseNaming.NameOf(root, BaseNames, LocalBases));

        /// <summary>Gives the base a name (empty, or the folder's own = no name of its own).</summary>
        public void RenameBase(string root, string name)
        {
            var local = LocalBases.FirstOrDefault(b => BaseNaming.SamePath(b.Path, root));
            if (local != null) local.Name = string.IsNullOrWhiteSpace(name) || name.Trim() == BaseNaming.FolderName(root) ? null : name.Trim();
            else BaseNaming.Set(BaseNames, root, name);
        }

        /// <summary>Makes a base of this computer only, or shared again, keeping its name and its place in the tree.</summary>
        public void SetBaseLocal(string root, bool local)
        {
            if (local == IsLocalBase(root)) return;
            var name = BaseNaming.NameOf(root, BaseNames, LocalBases);
            if (local)
            {
                BaseNaming.Set(BaseNames, root, null);
                LocalBases.Add(new LocalBase { Path = root, Name = name });
            }
            else
            {
                LocalBases.RemoveAll(b => BaseNaming.SamePath(b.Path, root));
                BaseNaming.Set(BaseNames, root, name);
            }
        }

        /// <summary>Takes a base out of every list (and its name with it).</summary>
        public void RemoveBase(string root)
        {
            Bases.RemoveAll(b => BaseNaming.SamePath(b, root));
            LocalBases.RemoveAll(b => BaseNaming.SamePath(b.Path, root));
            BaseNaming.Set(BaseNames, root, null);
            BaseGrouping.Put(BaseGroups, root, null);
        }

        /// <summary>Folder outside the inbox whose contents are moved into the inbox. Empty = off.</summary>
        public string WatchFolder { get; set; } = "";

        public WindowSettings Window { get; set; }
        public ShortcutKeys ShortcutKeys { get; set; } = new ShortcutKeys();

        /// <summary>Closing the window hides it in the tray instead of quitting, so the inbox watcher keeps working.</summary>
        public bool CloseToTray { get; set; } = true;

        /// <summary>System-wide shortcut that shows or hides the window from any program.</summary>
        public KeyChord GlobalHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt | Keys.Shift, Keys.W);

        /// <summary>System-wide: saves the selected text (or the clipboard) as a note in the Inbox, or a clipboard image as a PNG.</summary>
        public KeyChord CaptureHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt | Keys.Shift, Keys.N);

        /// <summary>System-wide: drag a screen region and save it as a PNG in the Inbox.</summary>
        public KeyChord ScreenshotHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt | Keys.Shift, Keys.P);

        /// <summary>System-wide shortcuts for the volume, mute and turning the screens off (as in DeskPanel); this computer only.</summary>
        public bool SystemKeysEnabled { get; set; } = true;
        public KeyChord VolumeUpHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt, Keys.Up);
        public KeyChord VolumeDownHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt, Keys.Down);
        public KeyChord MuteHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt, Keys.M);
        public KeyChord ScreenOffHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt, Keys.H);

        /// <summary>Mirrors the Run registry entry so the settings window can offer it; the registry is the real state.</summary>
        public bool StartWithWindows { get; set; }

        /// <summary>The "still running in the tray" balloon is shown once, not every time the window is closed.</summary>
        public bool TrayHintShown { get; set; }

        public AiSettings Ai { get; set; } = new AiSettings();

        /// <summary>DEVONthink of the Mac over the network (per computer, like the AI connection).</summary>
        public DevonthinkSettings Devonthink { get; set; } = new DevonthinkSettings();

        /// <summary>The server's feed reader for the «Lector» window (per computer: each one reaches the server by the name or address it can use).</summary>
        public string ReaderUrl { get; set; } = "";

        /// <summary>Where the web windows (Lector, CruciGramix, rePub) were and how big, by name, so they open the same way (per computer: the screens differ).</summary>
        public Dictionary<string, WindowPlace> WebWindows { get; set; } = new Dictionary<string, WindowPlace>();

        /// <summary>The daily update of every index (Configuración › Índices), per computer like the indexes: on, its hour («03:00») and the day it last ran.</summary>
        public bool IndexDailyUpdate { get; set; }
        public string IndexDailyTime { get; set; } = "03:00";
        public string IndexDailyLast { get; set; } = "";

        /// <summary>Thumbnails of PDF and ePub files in the icon view, kept beside the indexes (Configuración › Índices; per computer, like the indexes).</summary>
        public bool Thumbnails { get; set; } = true;

        /// <summary>CruciGramix and rePub, the web apps of the NAS that open in a window like the reader's (per computer, as the reader).</summary>
        public string CrucigramixUrl { get; set; } = Scrinium.Core.Config.ReaderAddress.CrucigramixDefault;
        public string RepubUrl { get; set; } = Scrinium.Core.Config.ReaderAddress.RepubDefault;

        public AudioSettings Audio { get; set; } = new AudioSettings();

        public SearchSettings Search { get; set; } = new SearchSettings();

        public RulesSettings Rules { get; set; } = new RulesSettings();

        public OcrSettings Ocr { get; set; } = new OcrSettings();

        public PdfAnnotationSettings PdfAnnotations { get; set; } = new PdfAnnotationSettings();

        /// <summary>Where the Inbox lives. Empty = under the user profile. Changed from Configuración, which also moves what is inside.</summary>
        public string InboxFolder { get; set; } = "";


        public ThemeSettings Theme { get; set; } = new ThemeSettings();

        /// <summary>Custom summary prompt; null while it equals the built-in one, so improvements to the default reach everyone.</summary>
        public string SummaryPrompt { get; set; }

        /// <summary>Custom translation prompt; null while it equals the built-in one.</summary>
        public string TranslationPrompt { get; set; }

        /// <summary>Where feed summaries (.md) are saved. Empty = the Inbox.</summary>
        public string FeedSummaryFolder { get; set; } = "";

        /// <summary>When moving or copying, propose the folders that hold documents similar to the selected one (needs up-to-date indexes).</summary>
        public bool SuggestFolders { get; set; } = true;

        /// <summary>Show, under the preview, the documents most like the one in view (needs up-to-date indexes). Per computer.</summary>
        public bool ShowSimilar { get; set; }

        /// <summary>The bases whose PDF annotations the «Anotaciones de los PDF» window reads in its «Las bases elegidas» scope. Per computer.</summary>
        public List<string> NotesBases { get; set; } = new List<string>();

        /// <summary>Annotations first found at or before this moment (UTC ticks) are no longer «new» in the annotations window: set when they are exported or marked as seen. Per computer.</summary>
        public long NotesSeenUntil { get; set; }

        /// <summary>Queries kept under "Búsquedas" in the tree.</summary>
        public List<SavedSearch> SavedSearches { get; set; } = new List<SavedSearch>();

        /// <summary>Last destinations of move, copy and go (newest first); they come first in the folder picker.</summary>
        public List<string> RecentFolders { get; set; } = new List<string>();

        /// <summary>Folders the user pinned in the picker (Ctrl+D there); always listed first.</summary>
        public List<string> FavoriteFolders { get; set; } = new List<string>();

        /// <summary>RSS sources shown under the "Feeds" branch of the tree.</summary>
        public List<Scrinium.Feeds.FeedSource> FeedSources { get; set; } = new List<Scrinium.Feeds.FeedSource>();

        /// <summary>Feed entries from the oldest to the newest (the way feed readers show them), so reading goes forward with j.</summary>
        public bool FeedOldestFirst { get; set; } = true;

        /// <summary>Moving to the next entry with J marks the one being left as read.</summary>
        public bool FeedAutoReadOnNext { get; set; }

        /// <summary>Name of the PDF profile used to print articles.</summary>
        public string FeedProfile { get; set; } = "A4";

        /// <summary>Extra stylesheet (a file in the css folder) added after the profile's, so its rules win. Empty = none.</summary>
        public string FeedCustomCss { get; set; } = "";

        /// <summary>Where article PDFs are written. Empty = the Inbox, so they enter the same filing flow as any other document.</summary>
        public string FeedPdfFolder { get; set; } = "";

        /// <summary>Second copy of everything the app produces (feed PDFs, summaries, audio results). Empty = no copies.</summary>
        public string CacheFolder { get; set; } = "";

        /// <summary>Where the Lucene indexes live. Empty = under the local profile. Movable at any time without re-indexing.</summary>
        public string IndexFolder { get; set; } = "";

        /// <summary>Style sheet of the rendered Markdown notes; null = the built-in one (MarkdownView.DefaultCss), so its improvements arrive by themselves.</summary>
        public string MarkdownCss { get; set; }

        public double TreeWidth { get; set; } = 250;
        public double ListWidth { get; set; } = 600;

        /// <summary>Vertical layout: the list above and the preview below (for narrow screens). ListHeight is the height of the list in it.</summary>
        public bool VerticalLayout { get; set; }
        public double ListHeight { get; set; } = 320;

        /// <summary>Last list view mode and sort column, applied to every folder (global, not per folder).</summary>
        public string ViewMode { get; set; } = "";
        public string Sort { get; set; } = "";

        /// <summary>Widths of the file list columns (name, date, type, size), comma separated; empty = the defaults.</summary>
        public string ListColumnWidths { get; set; } = "";

        // SCRINIUM_DATA / SCRINIUM_INBOX redirect all state, so automated tests never touch the real settings, indexes or inbox.
        public static string Dir => Environment.GetEnvironmentVariable("SCRINIUM_DATA") is string d && d.Length > 0
            ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrinium");

        public static bool IsDefaultDir => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SCRINIUM_DATA"));

        /// <summary>Short stable id of the data folder, used in names that must be unique per data folder (mutex, Run entry).</summary>
        public static string Suffix
        {
            get
            {
                using (var sha = System.Security.Cryptography.SHA1.Create())
                {
                    var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(Dir).TrimEnd('\\').ToUpperInvariant()));
                    return BitConverter.ToString(hash, 0, 4).Replace("-", "");
                }
            }
        }

        static string FilePath => Path.Combine(Dir, "config.json");

        /// <summary>
        /// In the user profile and not under <see cref="Dir"/>: rules refuse destinations inside the data folder, and the uninstaller
        /// can delete that folder while promising that the Inbox is left alone.
        /// </summary>
        public static string DefaultInboxPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".scrinium", "Inbox");

        public static string InboxPath => Environment.GetEnvironmentVariable("SCRINIUM_INBOX") is string i && i.Length > 0
            ? i
            : !string.IsNullOrWhiteSpace(InboxOverride) ? InboxOverride
            : DefaultInboxPath;

        /// <summary>The configured Inbox folder, set whenever the settings are loaded or saved (the static path is read from many places).</summary>
        public static string InboxOverride { get; set; } = "";

        public static Config Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
                    InboxOverride = config.InboxFolder ?? "";
                    // An earlier build saved the default language double-encoded
                    if (config.Ai != null && config.Ai.Language != null && config.Ai.Language.Contains("Ã")) config.Ai.Language = "español";
                    config.BaseNames = new Dictionary<string, string>(config.BaseNames ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
                    LoadLocalBases(config);
                    var order = config.Bases.ToList();
                    SharedConfig.ApplyTo(config);
                    AddLocalBases(config, order);
                    LoadGroups(config);
                    return config;
                }
            }
            catch (Exception ex) { App.Log("Config.Load", ex); }
            var fresh = new Config();
            LoadLocalBases(fresh);
            SharedConfig.ApplyTo(fresh);
            AddLocalBases(fresh, new List<string>());
            LoadGroups(fresh);
            return fresh;
        }

        static void LoadGroups(Config config)
        {
            config.BaseGroups = BaseGrouping.Clean(config.BaseGroups, config.Bases);
            BaseGrouping.AddLocal(config.BaseGroups, config.LocalBases);
            config.ExpandedGroups ??= new List<string>();
        }

        static void LoadLocalBases(Config config)
        {
            try { config.LocalBases = MachineSettings.Load().LocalBases.Select(b => b.Copy()).ToList(); }
            catch (Exception ex) { App.Log("Config.LoadLocalBases", ex); }
        }

        /// <summary>
        /// The shared file only brings the shared bases: each base of this computer goes back after the one it followed in config.json (<paramref name="order"/>),
        /// so its place in the tree survives; at the end when there is none.
        /// </summary>
        static void AddLocalBases(Config config, List<string> order)
        {
            foreach (var local in config.LocalBases)
            {
                if (config.Bases.Any(b => BaseNaming.SamePath(b, local.Path))) continue;
                var was = order.FindIndex(b => BaseNaming.SamePath(b, local.Path));
                var at = was < 0 ? config.Bases.Count : 0; // first in config.json (or after nothing still listed): first again
                for (var i = was - 1; i >= 0; i--)
                {
                    var before = config.Bases.FindIndex(b => BaseNaming.SamePath(b, order[i]));
                    if (before >= 0) { at = before + 1; break; }
                }
                config.Bases.Insert(at, local.Path);
            }
        }

        /// <summary>Writes this computer's bases to machine.json, only when they changed (the file also holds the sync and web settings).</summary>
        void SaveLocalBases()
        {
            try
            {
                var machine = MachineSettings.Load();
                if (machine.LoadError != null) return; // never replace a file that could not be read
                foreach (var local in LocalBases) local.Group = BaseGrouping.Of(BaseGroups, local.Path)?.Name;
                var wanted = LocalBases.Select(b => b.Copy()).ToList();
                if (JsonSerializer.Serialize(machine.LocalBases) == JsonSerializer.Serialize(wanted)) return;
                machine.LocalBases = wanted;
                machine.Save();
            }
            catch (Exception ex) { App.Log("Config.SaveLocalBases", ex); }
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
            SaveLocalBases();
            SharedConfig.Write(this);
        }
    }
}
