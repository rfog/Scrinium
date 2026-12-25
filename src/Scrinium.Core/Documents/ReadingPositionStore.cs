using System.Text.Json;

using Scrinium.Core.Platform;

namespace Scrinium.Core;

/// <summary>
/// Where the reading of each PDF (and, since Anaquel 2.1.0, each Markdown note) of the Inbox stopped (port of Anaquel 1.9.6 and 1.15.0, same file format). Kept in its own small file
/// (scrinium-pdf-positions.json in the shared folder when settings are shared, so every computer — Windows ones too — resumes in the same page; otherwise
/// pdf-positions.json in the local data folder). Keys are paths relative to the Inbox with «/», the same on every computer. Every change is
/// read-modify-write against the file on disk, so two computers do not overwrite each other's entries; only the 100 most recent are kept.
/// </summary>
public sealed class ReadingPositionStore
{
    public const string SharedFileName = "scrinium-pdf-positions.json";
    public const int MaxEntries = 100;

    private sealed class Entry
    {
        public int Page { get; set; }
        public int Total { get; set; }
        public string? Updated { get; set; }

        /// <summary>Markdown only (Anaquel 2.1.0): how far into block <see cref="Page"/> (0..1); PDFs leave it out.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public double? Within { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();
    private readonly Func<string> _inbox;
    private readonly Func<string> _file;

    /// <param name="inbox">The Inbox folder now.</param>
    /// <param name="sharedFolder">The shared settings folder, or empty when settings are not shared.</param>
    /// <param name="dataDirectory">The local data folder.</param>
    public ReadingPositionStore(Func<string> inbox, Func<string?> sharedFolder, string dataDirectory)
    {
        _inbox = inbox;
        _file = () => sharedFolder() is { Length: > 0 } shared ? Path.Combine(shared, SharedFileName) : Path.Combine(dataDirectory, "pdf-positions.json");
    }

    /// <summary>Path relative to the Inbox with «/», or null when the path is not a PDF inside it.</summary>
    public string? KeyOf(string path)
    {
        try
        {
            var inbox = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_inbox()));
            var full = Path.GetFullPath(path);
            if (string.IsNullOrEmpty(path) || !full.StartsWith(inbox + Path.DirectorySeparatorChar, PathSemantics.ComparisonForPath(inbox))) return null;
            return full[(inbox.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        }
        catch (Exception) { return null; }
    }

    public bool IsInboxPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) && KeyOf(path) is not null;

    /// <summary>A Markdown note of the Inbox: its reading place goes in the same file, as a block instead of a page (Anaquel 2.1.0).</summary>
    public bool IsInboxMarkdown(string path) => string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase) && KeyOf(path) is not null;

    /// <summary>Markdown: the block (1-based, among the page's top-level elements) at the top of the view and how far into it; (0, 0) = the start.</summary>
    public (int Block, double Within) SpotFor(string path)
    {
        if (KeyOf(path) is not { } key) return (0, 0);
        lock (Gate) return Read(_file()).TryGetValue(key, out var entry) && entry.Page > 0 ? (entry.Page, entry.Within ?? 0) : (0, 0);
    }

    /// <summary>Markdown: remembers the block at the top of the view; block 0 (the start) clears the entry.</summary>
    public void RememberSpot(string path, int block, int total, double within)
    {
        if (KeyOf(path) is not { } key || total <= 0) return;
        Mutate(map =>
        {
            if (block <= 0) return map.Remove(key);
            map[key] = new Entry
            {
                Page = Math.Min(block, total), Total = total, Within = Math.Round(Math.Clamp(within, 0, 1), 4),
                Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            };
            Trim(map);
            return true;
        });
    }

    /// <param name="toWrite">Being held by another program is then an error: taken for an empty file, writing it back would lose all it has.</param>
    private static Dictionary<string, Entry> Read(string file, bool toWrite = false)
    {
        try
        {
            if (Scrinium.Feeds.SyncedFile.ReadAllText(file) is { } text && JsonSerializer.Deserialize<Dictionary<string, Entry>>(text, Json) is { } loaded)
                return new Dictionary<string, Entry>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException || ex is IOException && !toWrite) { PlatformServices.Log.Warn($"Posiciones de PDF: no se pudo leer {file}: {ex.Message}"); }
        return new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Applies a change to the freshest content of the file and writes it back in one step (temporary file + rename).</summary>
    private void Mutate(Func<Dictionary<string, Entry>, bool> change)
    {
        lock (Gate)
        {
            try
            {
                var file = _file();
                var map = Read(file, toWrite: true);
                if (!change(map)) return;
                Scrinium.Feeds.SyncedFile.WriteAllText(file, JsonSerializer.Serialize(map, Json));
            }
            catch (Exception ex) { PlatformServices.Log.Warn("Posiciones de PDF: no se pudo guardar: " + ex.Message); }
        }
    }

    /// <summary>Keeps the <see cref="MaxEntries"/> most recently updated entries (the date format sorts as text).</summary>
    private static bool Trim(Dictionary<string, Entry> map)
    {
        if (map.Count <= MaxEntries) return false;
        foreach (var old in map.OrderByDescending(e => e.Value.Updated ?? "").Skip(MaxEntries).Select(e => e.Key).ToList()) map.Remove(old);
        return true;
    }

    /// <summary>
    /// Entries of PDFs that are no longer in the Inbox and, in the same write, the excess over <see cref="MaxEntries"/>. Nothing is judged orphan while
    /// the Inbox folder is missing or empty (an unsynced folder would look like "everything was deleted"). With <paramref name="apply"/> false it only
    /// counts. Returns how many entries go.
    /// </summary>
    public int CleanOrphans(bool apply)
    {
        var removed = 0;
        Mutate(map =>
        {
            var inbox = _inbox();
            bool reachable;
            try { reachable = Directory.Exists(inbox) && Directory.EnumerateFileSystemEntries(inbox).Any(); }
            catch (Exception) { reachable = false; }
            var gone = reachable
                ? map.Keys.Where(key => key.Split('/').Any(part => part is ".." or ".") || !File.Exists(Path.Combine(inbox, key.Replace('/', Path.DirectorySeparatorChar)))).ToList()
                : new List<string>();
            var copy = new Dictionary<string, Entry>(map, StringComparer.OrdinalIgnoreCase);
            foreach (var key in gone) copy.Remove(key);
            Trim(copy);
            removed = map.Count - copy.Count;
            if (!apply || removed == 0) return false;
            map.Clear();
            foreach (var pair in copy) map[pair.Key] = pair.Value;
            return true;
        });
        return removed;
    }

    /// <summary>The page to resume at (1-based), or 0 when nothing is remembered.</summary>
    public int PageFor(string path)
    {
        if (KeyOf(path) is not { } key) return 0;
        lock (Gate) return Read(_file()).TryGetValue(key, out var entry) && entry.Page > 1 ? entry.Page : 0;
    }

    /// <summary>Remembers where the reading stopped; the first page is the default, so it just clears the entry.</summary>
    public void Remember(string path, int page, int total)
    {
        if (KeyOf(path) is not { } key || total <= 0) return;
        Mutate(map =>
        {
            if (page <= 1) return map.Remove(key);
            map[key] = new Entry { Page = Math.Min(page, total), Total = total, Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
            Trim(map);
            return true;
        });
    }

    /// <summary>
    /// After a move, rename or delete (the destination is then a path that no longer exists): entries of what left the Inbox are dropped, and those of what
    /// stayed inside it under another name follow it. Folders carry every PDF under them.
    /// </summary>
    public void Moved(IEnumerable<(string From, string To)> items)
    {
        var changes = new List<(string From, string? To)>();
        foreach (var (fromPath, toPath) in items)
        {
            if (KeyOf(fromPath) is not { } from) continue;
            var exists = File.Exists(toPath) || Directory.Exists(toPath);
            var to = exists ? KeyOf(toPath) : null;
            if (to is not null && string.Equals(to, from, StringComparison.OrdinalIgnoreCase)) continue; // nothing moved
            changes.Add((from, to));
        }
        if (changes.Count == 0) return;

        Mutate(map =>
        {
            var touched = false;
            foreach (var (from, to) in changes)
            {
                var prefix = from + "/";
                var moving = map.Keys.Where(key => string.Equals(key, from, StringComparison.OrdinalIgnoreCase) || key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var key in moving)
                {
                    var entry = map[key];
                    map.Remove(key);
                    touched = true;
                    if (to is not null) map[to + key[from.Length..]] = entry;
                }
            }
            return touched;
        });
    }
}
