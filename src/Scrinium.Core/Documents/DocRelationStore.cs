using System.Text.Json;

using Scrinium.Core.Platform;

namespace Scrinium.Core;

/// <summary>
/// Which document comes from which (port of Anaquel 1.11.0–1.15.0, same file format): a summary, an OCR copy, a translation, the notes of a PDF, a joined
/// or reordered PDF point to the document they were made from. Every document that takes part gets a UUID, kept in a table <c>portable path → UUID</c>
/// that follows moves, renames and deletions (<see cref="Moved"/>), and the links are <c>derived UUID → origin UUID</c>, so editing or annotating a
/// document breaks nothing. Kept in its own file, <c>scrinium-relations.json</c>, in the shared folder when settings are shared (Windows reads the same),
/// else <c>relations.json</c> in the local data folder. Paths are stored portable: {Inbox}/file, {Alias}/sub/file, or the full path.
/// </summary>
public sealed class DocRelationStore
{
    public const string SharedFileName = "scrinium-relations.json";

    public sealed class Link
    {
        public string Derived { get; set; } = "";
        public string Origin { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Created { get; set; } = "";
    }

    private sealed class Store
    {
        /// <summary>Portable path → UUID.</summary>
        public Dictionary<string, string> Ids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<Link> Links { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();
    private readonly Func<string> _inbox;
    private readonly Func<IDictionary<string, string>> _roots;
    private readonly Func<string> _file;

    public DocRelationStore(Func<string> inbox, Func<string?> sharedFolder, Func<IDictionary<string, string>> roots, string dataDirectory)
    {
        _inbox = inbox;
        _roots = roots;
        _file = () => sharedFolder() is { Length: > 0 } shared ? Path.Combine(shared, SharedFileName) : Path.Combine(dataDirectory, "relations.json");
    }

    // ---- paths ----

    /// <summary>The path in the form that is the same on every computer: {Inbox}/x for the Inbox, {Alias}/x for a folder under an alias, else absolute.</summary>
    public string? KeyOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var full = Path.GetFullPath(path);
            var inbox = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_inbox()));
            if (PathSemantics.IsWithinRoot(full, inbox) && !PathSemantics.PathsEqual(full, inbox))
                return "{Inbox}/" + Path.GetRelativePath(inbox, full).Replace(Path.DirectorySeparatorChar, '/');
            var portable = PathAlias.MakePortable(full, _roots());
            return Path.DirectorySeparatorChar == '\\' ? portable.Replace('\\', '/') : portable;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The local path of a key, or null when it needs an alias this computer does not define.</summary>
    public string? PathOf(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        try
        {
            if (key.StartsWith("{Inbox}/", StringComparison.OrdinalIgnoreCase))
            {
                var relative = key["{Inbox}/".Length..].Replace('/', Path.DirectorySeparatorChar);
                return relative.Split(Path.DirectorySeparatorChar).Any(part => part is ".." or ".") ? null : Path.Combine(_inbox(), relative);
            }
            if (key.StartsWith('{'))
            {
                var resolved = PathAlias.Resolve(key, _roots());
                return resolved.StartsWith('{') ? null : resolved; // an alias this computer does not define
            }
            // An absolute path of another system (C:/… on a Mac) means nothing here
            return IsAbsoluteHere(key) ? key.Replace('/', Path.DirectorySeparatorChar) : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static bool IsAbsoluteHere(string key) => OperatingSystem.IsWindows()
        ? System.Text.RegularExpressions.Regex.IsMatch(key, @"^[A-Za-z]:[\\/]|^\\\\")
        : key.StartsWith('/');

    // ---- the file ----

    /// <param name="toWrite">Being held by another program is then an error: taken for an empty file, writing it back would lose all it has.</param>
    private static Store Read(string file, bool toWrite = false)
    {
        try
        {
            if (Scrinium.Feeds.SyncedFile.ReadAllText(file) is { } text && JsonSerializer.Deserialize<Store>(text, Json) is { } loaded)
            {
                loaded.Ids = new Dictionary<string, string>(loaded.Ids ?? new(), StringComparer.OrdinalIgnoreCase);
                loaded.Links ??= new List<Link>();
                return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException || ex is IOException && !toWrite) { PlatformServices.Log.Warn($"Relaciones: no se pudo leer {file}: {ex.Message}"); }
        return new Store();
    }

    /// <summary>A change applied to the freshest content of the file and written back in one step (temporary file + rename).</summary>
    private void Mutate(Func<Store, bool> change)
    {
        lock (Gate)
        {
            try
            {
                var file = _file();
                var store = Read(file, toWrite: true);
                if (!change(store)) return;
                Scrinium.Feeds.SyncedFile.WriteAllText(file, JsonSerializer.Serialize(store, Json));
            }
            catch (Exception ex) { PlatformServices.Log.Warn("Relaciones: no se pudo guardar: " + ex.Message); }
        }
    }

    private Store Snapshot() { lock (Gate) return Read(_file()); }

    private static string IdFor(Store store, string key)
    {
        if (!store.Ids.TryGetValue(key, out var id)) store.Ids[key] = id = Guid.NewGuid().ToString("D");
        return id;
    }

    // ---- API ----

    /// <summary>Records that <paramref name="derivedPath"/> was made from <paramref name="originPath"/> (kind: resumen, ocr, traducción, notas, unido…).</summary>
    public void Add(string derivedPath, string originPath, string kind)
    {
        var derived = KeyOf(derivedPath);
        var origin = KeyOf(originPath);
        if (derived is null || origin is null || string.Equals(derived, origin, StringComparison.OrdinalIgnoreCase)) return;
        Mutate(store =>
        {
            var d = IdFor(store, derived);
            var o = IdFor(store, origin);
            store.Links.RemoveAll(l => l.Derived == d && l.Origin == o); // making it again replaces the link, it does not stack
            store.Links.Add(new Link { Derived = d, Origin = o, Kind = kind, Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
            return true;
        });
    }

    /// <summary>The documents <paramref name="path"/> was made from, as (local path or null when missing, kind).</summary>
    public List<(string? Path, string Kind)> OriginsOf(string path)
    {
        var result = new List<(string?, string)>();
        if (KeyOf(path) is not { } key) return result;
        var store = Snapshot();
        if (!store.Ids.TryGetValue(key, out var id)) return result;
        foreach (var link in store.Links.Where(l => l.Derived == id)) result.Add((PathFromId(store, link.Origin), link.Kind));
        return result;
    }

    /// <summary>The documents made from <paramref name="path"/>, as (local path, kind); only those that still exist.</summary>
    public List<(string Path, string Kind)> DerivativesOf(string path)
    {
        var result = new List<(string, string)>();
        if (KeyOf(path) is not { } key) return result;
        var store = Snapshot();
        if (!store.Ids.TryGetValue(key, out var id)) return result;
        foreach (var link in store.Links.Where(l => l.Origin == id))
            if (PathFromId(store, link.Derived) is { } derived) result.Add((derived, link.Kind));
        return result;
    }

    /// <summary>The UUID of each document (created and stored if it has none yet), in one write: what a link to the document needs.</summary>
    public Dictionary<string, string> IdsFor(IEnumerable<string> paths)
    {
        var result = new Dictionary<string, string>(PathSemantics.Comparer);
        var keys = paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => (Path: p, Key: KeyOf(p))).Where(k => k.Key is not null).ToList();
        if (keys.Count == 0) return result;
        Mutate(store =>
        {
            var created = false;
            foreach (var (path, key) in keys)
            {
                if (!store.Ids.ContainsKey(key!)) created = true;
                result[path] = IdFor(store, key!);
            }
            return created;
        });
        return result;
    }

    /// <summary>The local path of the document with this UUID, or null when it is unknown, was deleted, or lives under an alias this computer lacks.</summary>
    public string? PathOfId(string id) => string.IsNullOrEmpty(id) ? null : PathFromId(Snapshot(), id);

    private string? PathFromId(Store store, string id)
    {
        var key = store.Ids.FirstOrDefault(p => p.Value == id).Key;
        var local = key is null ? null : PathOf(key);
        return local is not null && (File.Exists(local) || Directory.Exists(local)) ? local : null;
    }

    /// <summary>
    /// After a move, a rename or a delete (the destination is the path itself, now gone): the table follows the files. A folder carries everything under it.
    /// A deleted document loses its UUID and the links where it was the derived one; those where it was the origin stay, but its summaries lose their link to it
    /// (<see cref="DeadLinks"/>).
    /// </summary>
    public void Moved(IEnumerable<(string From, string To)> items)
    {
        var changes = new List<(string From, string? To)>();
        var deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // told as deleted, not a move whose destination cannot be seen
        foreach (var (fromPath, toPath) in items)
        {
            if (KeyOf(fromPath) is not { } from) continue;
            var exists = File.Exists(toPath) || Directory.Exists(toPath);
            var to = exists ? KeyOf(toPath) : null;
            if (to is not null && string.Equals(to, from, StringComparison.OrdinalIgnoreCase)) continue;
            changes.Add((from, to));
            if (!exists && PathSemantics.PathsEqual(fromPath, toPath)) deleted.Add(from);
        }
        if (changes.Count == 0) return;

        var orphans = new List<(string Summary, string Id)>();
        Mutate(store =>
        {
            var touched = false;
            foreach (var (from, to) in changes)
            {
                var prefix = from + "/";
                var affected = store.Ids.Keys.Where(k => string.Equals(k, from, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var key in affected)
                {
                    var id = store.Ids[key];
                    if (deleted.Contains(from))
                        foreach (var link in store.Links.Where(l => l.Origin == id && l.Kind == "resumen"))
                            if (PathFromId(store, link.Derived) is { } summary) orphans.Add((summary, id));
                    store.Ids.Remove(key);
                    touched = true;
                    if (to is not null) store.Ids[to + key[from.Length..]] = id;
                    else store.Links.RemoveAll(l => l.Derived == id);
                }
            }
            return touched;
        });
        foreach (var (summary, id) in orphans) DeadLinks.RemoveFrom(summary, id);
    }

    /// <summary>
    /// Drops what points to documents that no longer exist: links whose derived document is gone, and the UUIDs of gone documents no remaining link uses.
    /// A link whose origin is gone but whose derived document is still there stays. A document is only judged gone when the folder that should hold it is
    /// reachable here and not empty, and never under an alias this computer does not define (the file is shared). With <paramref name="apply"/> false it
    /// only counts. Returns (UUIDs removed, links removed).
    /// </summary>
    public (int Ids, int Links) CleanOrphans(bool apply)
    {
        var ids = 0;
        var links = 0;
        bool Prune(Store store)
        {
            var missing = store.Ids.Where(pair => IsGone(pair.Key)).Select(pair => pair.Value).ToHashSet();
            var known = store.Ids.Values.ToHashSet();
            links = store.Links.RemoveAll(l => !known.Contains(l.Derived) || missing.Contains(l.Derived));
            var used = store.Links.SelectMany(l => new[] { l.Derived, l.Origin }).ToHashSet();
            foreach (var key in store.Ids.Where(p => missing.Contains(p.Value) && !used.Contains(p.Value)).Select(p => p.Key).ToList())
            {
                store.Ids.Remove(key);
                ids++;
            }
            return ids > 0 || links > 0;
        }

        if (apply) Mutate(Prune);
        else Prune(Snapshot());
        return (ids, links);
    }

    private bool IsGone(string key)
    {
        var local = PathOf(key);
        if (local is null) return false; // an alias this computer lacks, or another system's path: not ours to judge
        if (File.Exists(local) || Directory.Exists(local)) return false;

        string? root;
        if (key.StartsWith("{Inbox}/", StringComparison.OrdinalIgnoreCase)) root = _inbox();
        else if (key.StartsWith('{'))
        {
            var close = key.IndexOf('}');
            root = close > 1 && _roots().TryGetValue(key[1..close], out var aliasRoot) ? aliasRoot : null;
        }
        else root = Path.GetPathRoot(local);

        try { return root is not null && Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any(); }
        catch (Exception) { return false; }
    }
}
