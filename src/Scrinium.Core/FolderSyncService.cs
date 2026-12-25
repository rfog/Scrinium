using Scrinium.Core.Platform;

namespace Scrinium.Core;

/// <summary>
/// Keeps the pairs of <see cref="FolderSync"/> in step while the app runs: a pass a few seconds after something changes in either folder (file system
/// watchers), one every <c>FolderSyncMinutes</c> for what a watcher misses (network shares, a disk mounted later), one shortly after starting, and the
/// ones asked for by hand. One pass at a time, for all the pairs.
/// </summary>
public sealed class FolderSyncService : IDisposable
{
    readonly string _dataDir;
    readonly Func<FolderSyncOptions> _options;
    readonly IAppLog _log;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly object _sync = new();
    readonly Dictionary<string, FolderPair> _pairs = new();
    readonly Dictionary<string, List<FileSystemWatcher>> _watchers = new();
    readonly Dictionary<string, Timer> _debounce = new();
    readonly HashSet<string> _running = new();
    readonly HashSet<string> _dirty = new();
    readonly Dictionary<string, FolderSyncResult> _last = new();
    Timer _periodic;
    bool _disposed;

    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    /// <param name="options">Called for each pass (trash, cloud placeholders).</param>
    public FolderSyncService(string dataDir, Func<FolderSyncOptions> options, IAppLog log)
    {
        _dataDir = dataDir;
        _options = options;
        _log = log;
    }

    /// <summary>After each automatic or manual pass that did something, stopped or had problems (on a worker thread).</summary>
    public event Action<FolderSyncResult> Completed;

    public FolderSyncResult LastResult(string pairId)
    {
        lock (_sync) return _last.TryGetValue(pairId, out var r) ? r : null;
    }

    public bool IsRunning(string pairId)
    {
        lock (_sync) return _running.Contains(pairId);
    }

    /// <summary>Sets the pairs to look after (the enabled ones) and how often to check all of them.</summary>
    public void Configure(IEnumerable<FolderPair> pairs, int minutes, bool startSoon = true)
    {
        lock (_sync)
        {
            if (_disposed) return;
            foreach (var list in _watchers.Values) foreach (var w in list) w.Dispose();
            _watchers.Clear();
            foreach (var t in _debounce.Values) t.Dispose();
            _debounce.Clear();
            _pairs.Clear();
            foreach (var pair in pairs ?? Enumerable.Empty<FolderPair>())
            {
                if (pair == null || !pair.Enabled || string.IsNullOrWhiteSpace(pair.Left) || string.IsNullOrWhiteSpace(pair.Right)) continue;
                var copy = pair.Clone();
                _pairs[copy.Id] = copy;
                _watchers[copy.Id] = new[] { copy.Left, copy.Right }.Select(root => Watch(copy.Id, root)).Where(w => w != null).ToList();
            }
            _periodic?.Dispose();
            _periodic = null;
            if (_pairs.Count == 0) return;
            var period = minutes > 0 ? TimeSpan.FromMinutes(minutes) : Timeout.InfiniteTimeSpan;
            var first = startSoon ? TimeSpan.FromSeconds(20) : period;
            _periodic = new Timer(_ => _ = RunAllAsync(manual: false), null, first, period);
        }
    }

    FileSystemWatcher Watch(string id, string root)
    {
        try
        {
            if (!Directory.Exists(root)) return null;
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            FileSystemEventHandler changed = (_, e) => { if (!Path.GetFileName(e.FullPath).StartsWith(".scrinium-sync-", StringComparison.Ordinal)) Schedule(id, Debounce); };
            watcher.Created += changed;
            watcher.Changed += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (_, e) => Schedule(id, Debounce);
            watcher.Error += (_, _) => Schedule(id, Debounce); // buffer overflow: some events were lost, a pass finds them
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            _log?.Warn("Carpetas emparejadas: no se puede vigilar " + root + " (se revisará cada pocos minutos)", ex);
            return null;
        }
    }

    void Schedule(string id, TimeSpan delay)
    {
        lock (_sync)
        {
            if (_disposed || !_pairs.ContainsKey(id)) return;
            if (_running.Contains(id)) { _dirty.Add(id); return; }
            if (_debounce.TryGetValue(id, out var timer)) timer.Change(delay, Timeout.InfiniteTimeSpan);
            else _debounce[id] = new Timer(_ => _ = RunPairAsync(id), null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    async Task RunPairAsync(string id)
    {
        FolderPair pair;
        lock (_sync)
        {
            if (!_pairs.TryGetValue(id, out pair)) return;
        }
        await RunAsync(pair, manual: false);
    }

    async Task RunAllAsync(bool manual)
    {
        List<FolderPair> pairs;
        lock (_sync) pairs = _pairs.Values.ToList();
        foreach (var pair in pairs) await RunAsync(pair, manual);
    }

    /// <summary>One pass of a pair. A manual one with <paramref name="allowManyDeletes"/> goes ahead past the deletion limit.</summary>
    public async Task<FolderSyncResult> RunAsync(FolderPair pair, bool manual, bool allowManyDeletes = false, bool dryRun = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        lock (_sync) { _running.Add(pair.Id); _dirty.Remove(pair.Id); }
        FolderSyncResult result;
        try
        {
            var options = _options?.Invoke() ?? new FolderSyncOptions();
            options.AllowManyDeletes = allowManyDeletes;
            options.DryRun = dryRun;
            result = await FolderSync.RunAsync(pair, _dataDir, options, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.Error("Carpetas emparejadas: «" + pair.Title + "»", ex);
            result = new FolderSyncResult(pair) { Aborted = true, AbortReason = ex.Message };
        }
        finally
        {
            bool again;
            lock (_sync) { _running.Remove(pair.Id); again = _dirty.Remove(pair.Id); }
            _gate.Release();
            if (again) Schedule(pair.Id, Debounce);
        }
        if (dryRun) return result;
        lock (_sync) _last[pair.Id] = result;
        Report(result, manual);
        if (result.Retry) Schedule(pair.Id, RetryDelay);
        if (result.Changed || result.Aborted || result.Problems.Count > 0 || manual)
            try { Completed?.Invoke(result); } catch (Exception ex) { _log?.Warn("Carpetas emparejadas: aviso", ex); }
        return result;
    }

    void Report(FolderSyncResult result, bool manual)
    {
        if (_log == null || result.Busy) return;
        var title = "Carpetas emparejadas «" + result.Pair.Title + "»" + (result.FirstSync ? " (primera vez)" : "") + ": ";
        if (result.Aborted) { _log.Warn(title + result.AbortReason); return; }
        if (!result.Changed && result.Problems.Count == 0 && !manual) return;
        _log.Info(title + result.Summary);
        foreach (var line in result.Changes.Take(300)) _log.Info("  " + line);
        if (result.Changes.Count > 300) _log.Info("  … y " + (result.Changes.Count - 300) + " más");
        foreach (var problem in result.Problems.Take(100)) _log.Warn("  " + problem);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            foreach (var list in _watchers.Values) foreach (var w in list) w.Dispose();
            _watchers.Clear();
            foreach (var t in _debounce.Values) t.Dispose();
            _debounce.Clear();
            _periodic?.Dispose();
        }
    }
}
