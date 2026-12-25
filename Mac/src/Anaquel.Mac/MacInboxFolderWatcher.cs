using System.Collections.Concurrent;
using System.Security;
using System.Text;

namespace Anaquel.Mac;

/// <summary>Moves stable, top-level entries from an optional drop folder into the Inbox.</summary>
internal sealed class MacInboxFolderWatcher : IDisposable
{
    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".tmp", ".part", ".partial", ".crdownload", ".download", ".filepart", ".opdownload" };
    private readonly string _inbox;
    private readonly string _data;
    private readonly string _indexes;
    private readonly string[] _bases;
    private readonly bool _forceCopyFallback;
    private readonly Func<string, bool>? _canReadSource;
    private readonly ConcurrentDictionary<string, string> _seen = new(PathSemantics.Comparer);
    private readonly ConcurrentDictionary<string, byte> _reportedUnreadable = new(PathSemantics.Comparer);
    private FileSystemWatcher? _watcher;
    private Timer? _timer;
    private int _scanning;
    public string? WatchFolder { get; private set; }
    public event Action<string>? Message;
    public event Action<string>? EntryMoved;

    public MacInboxFolderWatcher(string inbox, string data, string indexes, IEnumerable<string> bases)
        : this(inbox, data, indexes, bases, forceCopyFallback: false) { }

    internal MacInboxFolderWatcher(string inbox, string data, string indexes, IEnumerable<string> bases, bool forceCopyFallback)
        : this(inbox, data, indexes, bases, forceCopyFallback, canReadSource: null) { }

    internal MacInboxFolderWatcher(string inbox, string data, string indexes, IEnumerable<string> bases, bool forceCopyFallback,
        Func<string, bool>? canReadSource)
    {
        _inbox = Path.GetFullPath(inbox);
        _data = Path.GetFullPath(data);
        _indexes = Path.GetFullPath(indexes);
        _bases = bases.Select(Path.GetFullPath).ToArray();
        _forceCopyFallback = forceCopyFallback;
        _canReadSource = canReadSource;
    }

    public static string? Validate(string? folder, string inbox, string data, string indexes, IEnumerable<string> bases)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        if (!Path.IsPathRooted(folder)) return "La carpeta vigilada debe ser una ruta absoluta.";
        var path = Path.GetFullPath(folder);
        if (!Directory.Exists(path)) return "La carpeta vigilada no existe.";
        if (HasLinkInPath(path)) return "La ruta vigilada contiene un enlace simbólico.";
        foreach (var protectedRoot in new[] { inbox, data, indexes }.Concat(bases))
        {
            if (string.IsNullOrWhiteSpace(protectedRoot)) continue;
            var root = Path.GetFullPath(protectedRoot);
            if (Overlaps(path, root)) return "La carpeta vigilada no puede coincidir ni solaparse con el Inbox, los datos, los índices o una base.";
        }
        return null;
    }

    public void Start(string? folder)
    {
        Stop();
        var problem = Validate(folder, _inbox, _data, _indexes, _bases);
        if (problem is not null || string.IsNullOrWhiteSpace(folder)) return;
        WatchFolder = Path.GetFullPath(folder);
        _timer = new Timer(_ => ScanOnce(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
        try
        {
            _watcher = new FileSystemWatcher(WatchFolder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            _watcher.Created += (_, _) => Kick();
            _watcher.Renamed += (_, _) => Kick();
            _watcher.Changed += (_, _) => Kick();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            Message?.Invoke("No se pudo activar el aviso del sistema; se mantiene la revisión periódica: " + ex.Message);
        }
    }

    public void Stop()
    {
        WatchFolder = null;
        _timer?.Dispose(); _timer = null;
        if (_watcher is not null) { _watcher.EnableRaisingEvents = false; _watcher.Dispose(); _watcher = null; }
        _seen.Clear();
    }

    /// <summary>Runs one deterministic scan. An entry is moved only after its signature is unchanged in a later scan.</summary>
    public void ScanOnce()
    {
        var folder = WatchFolder;
        if (folder is null || Interlocked.Exchange(ref _scanning, 1) != 0) return;
        try
        {
            if (!Directory.Exists(folder)) { Stop(); Message?.Invoke("La carpeta vigilada ya no está disponible."); return; }
            Directory.CreateDirectory(_inbox);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                var watchFolder = WatchFolder;
                if (watchFolder is null || !PathSemantics.PathsEqual(folder, watchFolder)) return;
                try
                {
                    if (ShouldIgnore(path))
                    {
                        _seen.TryRemove(path, out _);
                        _reportedUnreadable.TryRemove(path, out _);
                        continue;
                    }
                    if (!Directory.Exists(path) && _canReadSource is not null && !_canReadSource(path))
                    {
                        if (_reportedUnreadable.TryAdd(path, 0))
                            Message?.Invoke($"No se movió «{Path.GetFileName(path)}»: el archivo cloud aún no está disponible localmente.");
                        continue;
                    }
                    _reportedUnreadable.TryRemove(path, out _);
                    var signature = Signature(path);
                    if (signature is null)
                    {
                        _seen.TryRemove(path, out _);
                        continue;
                    }
                    if (!_seen.TryGetValue(path, out var previous) || !string.Equals(previous, signature, StringComparison.Ordinal))
                    { _seen[path] = signature; continue; }
                    if (!Directory.Exists(path) && !CanOpenExclusively(path)) continue;
                    var moved = MoveUnique(path);
                    _seen.TryRemove(path, out _);
                    EntryMoved?.Invoke(moved);
                    Message?.Invoke("Movido al Inbox: " + Path.GetFileName(moved));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
                {
                    _seen.TryRemove(path, out _);
                    Message?.Invoke($"No se pudo mover {Path.GetFileName(path)}: {ex.Message}");
                }
            }
            foreach (var entry in _seen.Keys)
                if (!File.Exists(entry) && !Directory.Exists(entry)) _seen.TryRemove(entry, out _);
            foreach (var entry in _reportedUnreadable.Keys)
                if (!File.Exists(entry) && !Directory.Exists(entry)) _reportedUnreadable.TryRemove(entry, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        { Message?.Invoke("No se pudo revisar la carpeta vigilada: " + ex.Message); }
        finally { Volatile.Write(ref _scanning, 0); }
    }

    private string MoveUnique(string source)
    {
        return _canReadSource is null
            ? ManagedFileTransferService.MoveToFolder(source, _inbox, _forceCopyFallback)
            : ManagedFileTransferService.MoveToFolderWithReadPolicy(source, _inbox, _canReadSource, _forceCopyFallback);
    }

    private static string? Signature(string path)
    {
        if (Directory.Exists(path))
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            void Append(char kind, string entryPath, long length, long modifiedTicks)
            {
                var relative = Path.GetRelativePath(path, entryPath).Replace(Path.DirectorySeparatorChar, '/');
                var record = Encoding.UTF8.GetBytes($"{kind}\0{relative}\0{length}\0{modifiedTicks}\n");
                hash.AppendData(record);
            }

            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                Append('D', directory, 0, Directory.GetLastWriteTimeUtc(directory).Ticks);
                var directories = Directory.EnumerateDirectories(directory)
                    .OrderBy(dir => Path.GetFileName(dir), StringComparer.Ordinal)
                    .ToArray();
                foreach (var dir in directories.Reverse())
                {
                    if (IsLink(dir)) return null;
                    pending.Push(dir);
                }

                foreach (var file in Directory.EnumerateFiles(directory)
                             .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal))
                {
                    if (IsLink(file)) return null;
                    var info = new FileInfo(file);
                    if (TemporaryExtensions.Contains(info.Extension)) return "busy";
                    Append('F', file, info.Length, info.LastWriteTimeUtc.Ticks);
                }
            }
            return "dir:" + Convert.ToHexString(hash.GetHashAndReset());
        }
        var fileInfo = new FileInfo(path);
        return $"{fileInfo.Length}|{fileInfo.LastWriteTimeUtc.Ticks}";
    }

    private static bool ShouldIgnore(string path)
    {
        if (IsLink(path)) return true;
        var name = Path.GetFileName(path);
        if (name.Length == 0 || name[0] is '~' or '.' or '@' or '#') return true;
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Directory.Exists(path) && TemporaryExtensions.Contains(Path.GetExtension(name))) return true;
        try { return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0; }
        catch (IOException) { return true; }
    }

    private static bool CanOpenExclusively(string path)
    {
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Kick() => _timer?.Change(TimeSpan.FromMilliseconds(1500), TimeSpan.FromSeconds(4));
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static bool HasLinkInPath(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var current = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        { current = Path.Combine(current, part); if (Directory.Exists(current) && IsLink(current)) return true; }
        return false;
    }
    private static bool Overlaps(string a, string b) => IsSameOrInside(a, b) || IsSameOrInside(b, a);
    private static bool IsSameOrInside(string path, string root)
    {
        return PathSemantics.IsWithinRoot(path, root);
    }
    public void Dispose()
    {
        Stop();
        _reportedUnreadable.Clear();
    }
}
