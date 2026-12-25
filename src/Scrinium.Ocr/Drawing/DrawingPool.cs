using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scrinium.Ocr;

namespace Scrinium.Core;

/// <summary>The PDF engine of the system could not be used at all: nothing is known about the page.</summary>
public class DrawingUnavailableException : InvalidOperationException
{
    public DrawingUnavailableException(string message, Exception inner = null) : base(message, inner) { }
}

/// <summary>The PDF engine of the system does not come back from this page, or breaks with it. The other pages can be drawn.</summary>
public sealed class DrawingStuckException : DrawingUnavailableException
{
    public DrawingStuckException(string path, int index) : base("Windows no consigue dibujar la página " + (index + 1) + " de «" + Path.GetFileName(path) + "»") { }
}

/// <summary>The engine answered that it cannot draw the page (a damaged or protected PDF).</summary>
public sealed class DrawingRefusedException : InvalidOperationException
{
    public DrawingRefusedException(string message) : base(message) { }
}

/// <summary>A page to draw. One of <see cref="Width"/>, <see cref="Height"/> and <see cref="MaxSide"/> gives the size, in pixels.</summary>
public sealed record PageDrawing(string Path, int Index)
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int MaxSide { get; init; }
    /// <summary>PNG otherwise.</summary>
    public bool Jpeg { get; init; }
    public string Password { get; init; } = "";
    /// <summary>Draws from a copy in memory, so the file is not held open: whoever asks may replace it.</summary>
    public bool InMemory { get; init; }
}

/// <summary>Something that draws one page at a time and can be stopped whatever it is doing.</summary>
public interface IDrawingWorker
{
    bool Alive { get; }
    /// <summary>Null when there is no such page. <see cref="DrawingRefusedException"/> when it cannot be drawn; any other exception means that the worker is gone.</summary>
    Task<byte[]> DrawAsync(PageDrawing page);
    void Kill();
}

/// <summary>
/// Draws pages in other processes (<see cref="DrawingProcess"/>), because Windows.Data.Pdf spins forever on some pages, holding a lock of its whole process, and
/// native code cannot be stopped any other way. A worker that does not come back is killed and the next page
/// takes another. Several, so a stuck page does not hold up the rest.
/// </summary>
public sealed class DrawingPool : IDisposable
{
    /// <summary>The thumbnails of an index update draw up to four pages at once, and an OCR may be running.</summary>
    const int MaxWorkers = 5;
    const int MaxBadPages = 3;

    readonly Func<IDrawingWorker> _start;
    readonly SemaphoreSlim _free = new SemaphoreSlim(MaxWorkers);
    readonly object _lock = new object();
    readonly List<IDrawingWorker> _all = new List<IDrawingWorker>();
    readonly List<Idle> _idle = new List<Idle>();
    readonly Dictionary<string, HashSet<int>> _bad = new Dictionary<string, HashSet<int>>();
    readonly Timer _timer;
    bool _disposed;

    sealed record Idle(IDrawingWorker Worker, string Path, long Since);

    public DrawingPool(Func<IDrawingWorker> start)
    {
        _start = start;
        _timer = new Timer(_ => StopIdle());
    }

    /// <summary>A page of a large scan takes a few seconds.</summary>
    internal TimeSpan Limit { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long a cancelled drawing may still take before its worker is killed: most end by then, and starting another costs more.</summary>
    internal TimeSpan CancelGrace { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a worker with nothing to do is kept: it gives back all its memory when it goes.</summary>
    internal TimeSpan IdleTime { get; set; } = TimeSpan.FromSeconds(30);

    internal int Running { get { lock (_lock) return _all.Count; } }

    /// <summary>Null when there is no such page.</summary>
    public async Task<byte[]> DrawAsync(PageDrawing page, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var document = DocumentKey(page.Path);
        lock (_lock)
            if (_bad.TryGetValue(document, out var pages) && (pages.Contains(page.Index) || pages.Count >= MaxBadPages)) throw new DrawingStuckException(page.Path, page.Index);

        await _free.WaitAsync(ct).ConfigureAwait(false);
        var release = true;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var worker = Rent(page.Path);
                var drawing = Task.Run(() => worker.DrawAsync(page));
                if (!await EndsWithinAsync(drawing, Limit, ct).ConfigureAwait(false))
                {
                    if (ct.IsCancellationRequested)
                    {
                        release = false; // its place is taken until it ends or is killed
                        _ = LeaveAsync(worker, drawing, page.Path);
                        throw new OperationCanceledException(ct);
                    }
                    Discard(worker, drawing);
                    OcrLog.Warn("Windows no ha terminado de dibujar la página " + (page.Index + 1) + " de " + page.Path + " en " + Limit.TotalSeconds.ToString("0") + " s: se cierra el proceso que la dibujaba");
                    throw Bad(document, page);
                }
                try
                {
                    var image = await drawing.ConfigureAwait(false);
                    GiveBack(worker, page.Path);
                    return image;
                }
                catch (DrawingRefusedException) { GiveBack(worker, page.Path); throw; }
                catch (Exception ex)
                {
                    // Once can be bad luck (someone ended the process); twice is the page
                    Discard(worker, drawing);
                    if (attempt == 1) continue;
                    OcrLog.Warn("El proceso que dibujaba la página " + (page.Index + 1) + " de " + page.Path + " se ha cerrado solo dos veces: " + ex.Message);
                    throw Bad(document, page);
                }
            }
        }
        finally { if (release) _free.Release(); }
    }

    DrawingStuckException Bad(string document, PageDrawing page)
    {
        lock (_lock)
        {
            if (!_bad.TryGetValue(document, out var pages)) _bad[document] = pages = new HashSet<int>();
            pages.Add(page.Index);
        }
        return new DrawingStuckException(page.Path, page.Index);
    }

    /// <summary>A file that changes is another document.</summary>
    static string DocumentKey(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? path + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks : path;
    }

    async Task LeaveAsync(IDrawingWorker worker, Task drawing, string path)
    {
        try
        {
            if (await EndsWithinAsync(drawing, CancelGrace, CancellationToken.None).ConfigureAwait(false) && (drawing.IsCompletedSuccessfully || drawing.Exception?.InnerException is DrawingRefusedException)) GiveBack(worker, path);
            else Discard(worker, drawing);
        }
        finally { _free.Release(); }
    }

    /// <summary>In short steps and not one long wait, whose time would also run while the computer sleeps.</summary>
    static async Task<bool> EndsWithinAsync(Task drawing, TimeSpan limit, CancellationToken ct)
    {
        var step = TimeSpan.FromMilliseconds(Math.Clamp(limit.TotalMilliseconds / 4, 1, 1000));
        for (var waited = TimeSpan.Zero; waited < limit && !ct.IsCancellationRequested; waited += step)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var first = await Task.WhenAny(drawing, Task.Delay(step, stop.Token)).ConfigureAwait(false);
            stop.Cancel();
            if (first == drawing) return true;
        }
        return false;
    }

    /// <summary>The one that has the document open if there is one, else the last used.</summary>
    IDrawingWorker Rent(string path)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (_idle.Count > 0)
            {
                var at = _idle.FindLastIndex(i => i.Path == path);
                if (at < 0) at = _idle.Count - 1;
                var worker = _idle[at].Worker;
                _idle.RemoveAt(at);
                if (worker.Alive) return worker;
                _all.Remove(worker);
                worker.Kill();
            }
        }
        IDrawingWorker started;
        try { started = _start(); }
        catch (Exception ex) { throw new DrawingUnavailableException("no se pudo abrir el proceso que dibuja los PDF: " + ex.Message, ex); }
        lock (_lock)
        {
            if (!_disposed) { _all.Add(started); return started; }
        }
        started.Kill();
        throw new ObjectDisposedException(nameof(DrawingPool));
    }

    void GiveBack(IDrawingWorker worker, string path)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _idle.Add(new Idle(worker, path, Environment.TickCount64));
            _timer.Change(IdleTime, Timeout.InfiniteTimeSpan);
        }
    }

    void Discard(IDrawingWorker worker, Task drawing)
    {
        lock (_lock) _all.Remove(worker);
        _ = drawing.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        worker.Kill();
    }

    void StopIdle()
    {
        List<IDrawingWorker> old;
        lock (_lock)
        {
            if (_disposed) return;
            var limit = Environment.TickCount64 - (long)IdleTime.TotalMilliseconds + 50; // the timer may come a little early
            old = _idle.Where(i => i.Since <= limit).Select(i => i.Worker).ToList();
            _idle.RemoveAll(i => old.Contains(i.Worker));
            _all.RemoveAll(old.Contains);
            if (_idle.Count > 0) _timer.Change(IdleTime, Timeout.InfiniteTimeSpan);
        }
        foreach (var worker in old) worker.Kill();
    }

    /// <summary>Kills them all, busy or not.</summary>
    public void Dispose()
    {
        List<IDrawingWorker> all;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            all = _all.ToList();
            _all.Clear();
            _idle.Clear();
        }
        _timer.Dispose();
        foreach (var worker in all) worker.Kill();
    }
}
