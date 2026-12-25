using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Core.Platform;

namespace Scrinium.Core
{
    /// <summary>
    /// Finds the files that arrive in the Inbox (downloads moved in by the watcher, captures, notes saved by the app, a drop) and hands them over once each has stopped
    /// changing, so the rules marked «al llegar» can be applied. Only arrivals are handled: what was in the Inbox when it started is never touched, and what a rule
    /// produced is marked as handled so it does not start another round. The watcher can drop events (sync clients, network folders), so the folder is also read every
    /// few seconds. <paramref name="onReady"/> runs on a thread-pool thread, one batch at a time; the app brings the result to its window.
    /// </summary>
    internal sealed class InboxArrivals : IDisposable
    {
        readonly Func<IReadOnlyList<string>, Task> _onReady;
        readonly TimeSpan _settleEvery;
        readonly TimeSpan _reconcileEvery;
        readonly int _maxWaits;
        readonly object _gate = new object();
        readonly Dictionary<string, long> _pending = new Dictionary<string, long>(PathSemantics.Comparer); // path → size seen last time
        readonly Dictionary<string, int> _waits = new Dictionary<string, int>(PathSemantics.Comparer);
        readonly HashSet<string> _handled = new HashSet<string>(PathSemantics.Comparer);
        FileSystemWatcher _watcher;
        Timer _settleTimer, _reconcileTimer;
        string _folder;
        bool _busy, _reconciling;

        public InboxArrivals(Func<IReadOnlyList<string>, Task> onReady, TimeSpan? settleEvery = null, TimeSpan? reconcileEvery = null, int maxWaits = 30)
        {
            _onReady = onReady;
            _settleEvery = settleEvery ?? TimeSpan.FromSeconds(2);
            _reconcileEvery = reconcileEvery ?? TimeSpan.FromSeconds(5);
            _maxWaits = maxWaits;
        }

        /// <summary>The folder being watched, or null.</summary>
        public string Folder { get { lock (_gate) return _watcher == null ? null : _folder; } }

        /// <summary>
        /// Starts (or restarts) on <paramref name="folder"/>. What is already there is remembered as handled. With <paramref name="watch"/> false nothing is watched (no rule
        /// wants arrivals) but the files present are still remembered, so switching a rule on later does not process the old ones.
        /// </summary>
        public void Start(string folder, bool watch)
        {
            lock (_gate)
            {
                if (watch && _watcher != null && PathSemantics.PathsEqual(_folder, folder)) return;
                StopLocked();
                _folder = folder;
                try
                {
                    Directory.CreateDirectory(folder);
                    Remember(EnumerateFiles(folder));
                    if (!watch) return;
                    _watcher = new FileSystemWatcher(folder)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        IncludeSubdirectories = false,
                    };
                    _watcher.Created += (_, e) => Enqueue(e.FullPath);
                    _watcher.Renamed += (_, e) => Enqueue(e.FullPath);
                    _watcher.Error += (_, e) => { PlatformServices.Log.Warn("Monitor del Inbox: " + e.GetException().Message + "; la lectura periódica sigue activa"); Reconcile(); };
                    _settleTimer = new Timer(_ => Settle().GetAwaiter().GetResult(), null, Timeout.Infinite, Timeout.Infinite);
                    _reconcileTimer = new Timer(_ => Reconcile(), null, _reconcileEvery, _reconcileEvery);
                    _watcher.EnableRaisingEvents = true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    PlatformServices.Log.Warn("No se pudo vigilar el Inbox " + folder, ex);
                    StopLocked();
                }
            }
        }

        public void Stop() { lock (_gate) StopLocked(); }

        void StopLocked()
        {
            _watcher?.Dispose(); _watcher = null;
            _settleTimer?.Dispose(); _settleTimer = null;
            _reconcileTimer?.Dispose(); _reconcileTimer = null;
            _pending.Clear(); _waits.Clear();
        }

        /// <summary>Files that must not be processed again: what a rule made, what it moved or renamed.</summary>
        public void MarkHandled(IEnumerable<string> paths)
        {
            lock (_gate)
                foreach (var path in paths) { _handled.Add(path); _pending.Remove(path); _waits.Remove(path); }
        }

        public bool IsHandled(string path) { lock (_gate) return _handled.Contains(path); }

        public void Forget() { lock (_gate) { _pending.Clear(); _waits.Clear(); _handled.Clear(); } }

        public void Dispose() { Stop(); }

        // ---- finding arrivals ----

        void Remember(IEnumerable<string> current)
        {
            var present = new HashSet<string>(current, PathSemantics.Comparer);
            _handled.RemoveWhere(p => !present.Contains(p)); // what left the Inbox is forgotten, so a file that comes back with the same name is a new arrival
            _handled.UnionWith(present);
        }

        void Enqueue(string path)
        {
            var name = Path.GetFileName(path);
            if (name.Length == 0 || name[0] == '.' || name[0] == '~') return;
            if (FolderSync.IsHalfMade(name)) return; // a rule would summarise the half-made PDF of an OCR; the finished file arrives under its own name
            lock (_gate)
            {
                if (_handled.Contains(path) || _settleTimer == null) return;
                if (!File.Exists(path)) return; // folders and files already gone
                if (!_pending.ContainsKey(path)) _pending[path] = -1;
                _settleTimer.Change(_settleEvery, _settleEvery);
            }
        }

        void Reconcile()
        {
            string folder;
            lock (_gate) { if (_reconciling || _watcher == null) return; _reconciling = true; folder = _folder; }
            try
            {
                var present = new HashSet<string>(EnumerateFiles(folder), PathSemantics.Comparer);
                string[] fresh;
                lock (_gate)
                {
                    if (_watcher == null || !PathSemantics.PathsEqual(folder, _folder)) return;
                    // Looked at again: a file made and marked while the folder was being read is not in the list, and forgetting it would start a rule on its own result
                    _handled.RemoveWhere(p => !present.Contains(p) && !File.Exists(p));
                    fresh = present.Where(p => !_handled.Contains(p)).ToArray();
                }
                foreach (var path in fresh) Enqueue(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { PlatformServices.Log.Warn("No se pudo leer el Inbox para las reglas", ex); }
            finally { lock (_gate) _reconciling = false; }
        }

        /// <summary>The files directly in the folder, without hidden, system or linked ones.</summary>
        internal static string[] EnumerateFiles(string folder)
        {
            if (!Directory.Exists(folder)) return new string[0];
            return Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly).Where(path =>
            {
                try { return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
            }).ToArray();
        }

        /// <summary>A tick: the files whose size did not change since the last one and that can be opened are ready; the ones that never settle are given up.</summary>
        internal async Task Settle()
        {
            List<string> ready;
            lock (_gate)
            {
                if (_busy) return;
                _busy = true;
                ready = new List<string>();
                foreach (var path in _pending.Keys.ToList())
                {
                    try
                    {
                        if (!File.Exists(path)) { Drop(path); continue; }
                        var size = new FileInfo(path).Length;
                        var settled = _pending[path] == size && CanOpenExclusively(path);
                        _pending[path] = size;
                        _waits.TryGetValue(path, out var waits);
                        _waits[path] = waits + 1;
                        if (settled) ready.Add(path);
                        else if (waits >= _maxWaits) Drop(path); // never settled: give up
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { Drop(path); }
                }
                foreach (var path in ready) { Drop(path); _handled.Add(path); }
                if (_pending.Count == 0) _settleTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            try { if (ready.Count > 0) await _onReady(ready).ConfigureAwait(false); }
            catch (Exception ex) { PlatformServices.Log.Warn("Reglas al llegar al Inbox", ex); }
            finally { lock (_gate) _busy = false; }
        }

        void Drop(string path) { _pending.Remove(path); _waits.Remove(path); }

        internal static bool CanOpenExclusively(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
