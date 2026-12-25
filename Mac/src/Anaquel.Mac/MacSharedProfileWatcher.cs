namespace Anaquel.Mac;

/// <summary>Debounces changes to a cloud-synced shared profile without applying them automatically.</summary>
internal sealed class MacSharedProfileWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly Timer _retryTimer;
    private readonly Action _changed;
    private readonly string _folder;
    private FileSystemWatcher? _watcher;
    private bool _disposed;

    public MacSharedProfileWatcher(string folder, Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        _changed = changed;
        _timer = new Timer(_ => NotifyChanged(), null, Timeout.Infinite, Timeout.Infinite);
        _retryTimer = new Timer(_ => RetryWatcher(), null, Timeout.Infinite, Timeout.Infinite);

        _folder = Path.GetFullPath(folder);
        lock (_gate)
            if (!TryStartWatcherLocked()) ScheduleWatcherRetryLocked();
    }

    private bool TryStartWatcherLocked()
    {
        if (_disposed || !Directory.Exists(_folder)) return false;
        FileSystemWatcher? candidate = null;
        try
        {
            candidate = new FileSystemWatcher(_folder, "scrinium-shared.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            candidate.Created += OnChanged;
            candidate.Changed += OnChanged;
            candidate.Deleted += OnChanged;
            candidate.Renamed += OnRenamed;
            candidate.Error += OnError;
            candidate.EnableRaisingEvents = true;
            _watcher = candidate;
            candidate = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            candidate?.Dispose();
            return false;
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs args) => Schedule();

    private void OnRenamed(object sender, RenamedEventArgs args) => Schedule();

    private void OnError(object sender, ErrorEventArgs args)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _watcher?.Dispose();
            _watcher = null;
            if (TryStartWatcherLocked()) _retryTimer.Change(Timeout.Infinite, Timeout.Infinite);
            else ScheduleWatcherRetryLocked();
        }
        Schedule();
    }

    private void RetryWatcher()
    {
        var restored = false;
        lock (_gate)
        {
            if (_disposed) return;
            if (_watcher is not null)
            {
                _retryTimer.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            restored = TryStartWatcherLocked();
            if (restored) _retryTimer.Change(Timeout.Infinite, Timeout.Infinite);
            else ScheduleWatcherRetryLocked();
        }
        if (restored) Schedule();
    }

    private void ScheduleWatcherRetryLocked() => _retryTimer.Change(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));

    private void Schedule()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _timer.Change(TimeSpan.FromMilliseconds(700), Timeout.InfiniteTimeSpan);
        }
    }

    private void NotifyChanged()
    {
        lock (_gate)
            if (_disposed) return;
        _changed();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            _retryTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _watcher?.Dispose();
            _watcher = null;
        }
        _timer.Dispose();
        _retryTimer.Dispose();
    }
}
