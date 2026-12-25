namespace Anaquel.Mac;

/// <summary>Debounces external changes to the folder currently shown in the file list.</summary>
internal sealed class MacCurrentFolderWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly Timer _timer;
    private FileSystemWatcher? _watcher;
    private string? _folder;
    private bool _disposed;
    private readonly object _starting = new();
    private int _turn;

    public event Action<string>? FolderChanged;

    public MacCurrentFolderWatcher() => _timer = new Timer(_ => NotifyChanged(), null, Timeout.Infinite, Timeout.Infinite);

    public string? Folder { get { lock (_gate) return _folder; } }

    public void Watch(string? folder)
    {
        var fullPath = string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) ? null : Path.GetFullPath(folder);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (PathsEqual(_folder, fullPath)) return;
            StopWatcherLocked();
            _folder = fullPath;
            if (fullPath is not null) StartInBackgroundLocked(fullPath);
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs args) => Schedule();

    private void OnError(object sender, ErrorEventArgs args)
    {
        lock (_gate)
        {
            if (_disposed || _folder is null) return;
            StopWatcherLocked();
            StartInBackgroundLocked(_folder);
        }
        Schedule();
    }

    /// <summary>
    /// Never on the caller's thread, which is the window's: on macOS .NET calls sync() when a watcher starts, which writes out every disk, and with a busy one
    /// changing folder froze the window for seconds.
    /// </summary>
    private void StartInBackgroundLocked(string folder)
    {
        var turn = _turn;
        var seen = ChangedAt(folder);
        Task.Run(() =>
        {
            // One at a time: going through many folders in a row starts only the last
            lock (_starting)
            {
                lock (_gate) { if (turn != _turn) return; }
                FileSystemWatcher? watcher = null;
                try
                {
                    watcher = new FileSystemWatcher(folder)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        IncludeSubdirectories = false,
                    };
                    watcher.Created += OnChanged;
                    watcher.Deleted += OnChanged;
                    watcher.Renamed += OnChanged;
                    watcher.Changed += OnChanged;
                    watcher.Error += OnError;
                    watcher.EnableRaisingEvents = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
                {
                    // Manual refresh remains available if the volume cannot be watched.
                    watcher?.Dispose();
                    lock (_gate) { if (turn == _turn) _folder = null; }
                    return;
                }
                lock (_gate)
                {
                    if (turn == _turn) { _watcher = watcher; watcher = null; }
                }
                if (watcher is not null) { watcher.Dispose(); return; }
            }
            // What came or went while it was starting
            if (ChangedAt(folder) != seen) Schedule();
        });
    }

    private static DateTime ChangedAt(string folder)
    {
        try { return Directory.GetLastWriteTimeUtc(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    private void Schedule()
    {
        lock (_gate)
        {
            if (_disposed || _folder is null) return;
            _timer.Change(TimeSpan.FromMilliseconds(500), Timeout.InfiniteTimeSpan);
        }
    }

    private void NotifyChanged()
    {
        string? folder;
        lock (_gate)
        {
            if (_disposed || _folder is null) return;
            folder = _folder;
        }
        if (Directory.Exists(folder)) FolderChanged?.Invoke(folder);
    }

    private void StopWatcherLocked()
    {
        _turn++;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        if (_watcher is null) return;
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _watcher = null;
    }

    private static bool PathsEqual(string? left, string? right) => left is null
        ? right is null
        : right is not null && PathSemantics.PathsEqual(left, right);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopWatcherLocked();
            _folder = null;
        }
        _timer.Dispose();
    }
}
