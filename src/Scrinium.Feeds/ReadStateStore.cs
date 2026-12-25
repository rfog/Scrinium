using System.Text.Json;

namespace Scrinium.Feeds;

/// <summary>
/// "Read" state: entries already handled, independent of whatever read flag the feed service keeps. It is a plain id → date map; old marks
/// are dropped on save because those entries have long left the feeds. The file may live in a synced folder shared by several computers, so
/// loading and saving merge with what is on disk: a mark made elsewhere is kept, and only a mark removed here is removed.
/// </summary>
public sealed class ReadStateStore
{
    const int MaxStateBytes = 32 * 1024 * 1024;
    readonly string _path;
    readonly object _gate = new object();
    Dictionary<string, DateTimeOffset> _marks = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    // Marks removed since the last save: the merge must not bring them back from the file.
    readonly HashSet<string> _removed = new HashSet<string>(StringComparer.Ordinal);

    public ReadStateStore(string path) { _path = path; }

    static Dictionary<string, DateTimeOffset> ReadFile(string path)
    {
        if (!File.Exists(path)) return new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxStateBytes)
            throw new InvalidDataException($"El estado de lectura supera el límite de {MaxStateBytes / (1024 * 1024)} MiB; se conserva sin modificar.");
        using var bounded = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (bounded.Length + read > MaxStateBytes)
                throw new InvalidDataException($"El estado de lectura supera el límite de {MaxStateBytes / (1024 * 1024)} MiB; se conserva sin modificar.");
            bounded.Write(chunk, 0, read);
        }
        bounded.Position = 0;
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(bounded);
            if (loaded is not null) return new Dictionary<string, DateTimeOffset>(loaded, StringComparer.Ordinal);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("El estado de lectura no contiene JSON válido; se conserva sin modificar.", ex);
        }
        throw new InvalidDataException("El estado de lectura no contiene un objeto JSON válido; se conserva sin modificar.");
    }

    public void Load()
    {
        lock (_gate)
        {
            try { _marks = ReadFile(_path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                _marks = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            }
            _removed.Clear();
        }
    }

    /// <summary>Adds the marks of another file (older state kept in a previous place) without overwriting newer ones.</summary>
    public void Import(string otherPath)
    {
        lock (_gate)
            foreach (var pair in ReadFile(otherPath))
                if (!_marks.ContainsKey(pair.Key)) _marks[pair.Key] = pair.Value;
    }

    /// <summary>Brings in what other computers marked since this one last looked.</summary>
    public void Merge()
    {
        lock (_gate)
        {
            Dictionary<string, DateTimeOffset> disk;
            try { disk = ReadFile(_path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return; }
            foreach (var pair in disk)
                if (!_removed.Contains(pair.Key) && !_marks.ContainsKey(pair.Key)) _marks[pair.Key] = pair.Value;
        }
    }

    public bool IsRead(string id) { lock (_gate) return _marks.ContainsKey(id); }

    /// <summary>Checks the source-scoped ID, an explicit unread override, and a pre-scoping mark if one exists.</summary>
    public bool IsRead(FeedEntry entry)
    {
        lock (_gate)
        {
            // Old builds recorded "unread" as an override key; it still wins over a mark of the same entry.
            if (_marks.ContainsKey(UnreadOverrideKey(entry.Id))) return false;
            if (!_removed.Contains(entry.Id) && _marks.ContainsKey(entry.Id)) return true;
            return entry.LegacyId is { } legacyId && !_removed.Contains(legacyId) && _marks.ContainsKey(legacyId);
        }
    }

    public void MarkRead(string id) { lock (_gate) { _marks[id] = DateTimeOffset.UtcNow; _removed.Remove(id); } }

    public void MarkRead(FeedEntry entry)
    {
        lock (_gate)
        {
            var unreadOverride = UnreadOverrideKey(entry.Id);
            _marks.Remove(unreadOverride);
            _removed.Add(unreadOverride);
            // Both keys: Windows and Linux only know the unscoped id the feed gives, the scoped one keeps feeds apart here.
            var now = DateTimeOffset.UtcNow;
            _marks[entry.Id] = now;
            _removed.Remove(entry.Id);
            if (entry.LegacyId is { } legacy)
            {
                _marks[legacy] = now;
                _removed.Remove(legacy);
            }
        }
    }

    public void MarkUnread(string id) { lock (_gate) { _marks.Remove(id); _removed.Add(id); } }

    public void MarkUnread(FeedEntry entry)
    {
        lock (_gate)
        {
            // Removal (not an override key) so the shared file stays a plain id -> date map the other apps understand.
            _marks.Remove(entry.Id);
            _removed.Add(entry.Id);
            if (entry.LegacyId is { } legacy)
            {
                _marks.Remove(legacy);
                _removed.Add(legacy);
            }
            var unreadOverride = UnreadOverrideKey(entry.Id);
            _marks.Remove(unreadOverride);
            _removed.Add(unreadOverride);
        }
    }

    private static string UnreadOverrideKey(string id) => "\0AnaquelMac.Unread:" + id;

    public void Save(int retentionDays = 180)
    {
        lock (_gate)
        {
            // Never turn a transient/invalid read into an empty write over the shared state file.
            var disk = SyncedFile.WhenFree(() => ReadFile(_path));
            foreach (var pair in disk)
                if (!_removed.Contains(pair.Key) && !_marks.ContainsKey(pair.Key)) _marks[pair.Key] = pair.Value;
            var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(retentionDays, 1));
            foreach (var stale in _marks.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList()) _marks.Remove(stale);

            var json = JsonSerializer.Serialize(_marks);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxStateBytes)
                throw new InvalidDataException($"El estado de lectura supera el límite de {MaxStateBytes / (1024 * 1024)} MiB; no se guarda un archivo parcial.");
            SyncedFile.WriteAllText(_path, json);
            _removed.Clear();
        }
    }
}
