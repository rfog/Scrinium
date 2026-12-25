using System.Diagnostics;
using Scrinium.Core;
using Xunit;

/// <summary>Drawing pages in processes that are killed when they do not come back (Windows.Data.Pdf spins forever on some pages).</summary>
public sealed class DrawingPoolTests : IDisposable
{
    readonly string _file = Path.Combine(Path.GetTempPath(), "scrinium-draw-" + Guid.NewGuid().ToString("N") + ".pdf");
    readonly List<FakeWorker> _started = new();
    readonly DrawingPool _pool;
    Func<PageDrawing, Task<byte[]>> _draw = page => Task.FromResult(new[] { (byte)page.Index });

    public DrawingPoolTests()
    {
        File.WriteAllBytes(_file, LaminaTextTests.Pdf("BT /F1 24 Tf 20 100 Td (Hola) Tj ET"));
        _pool = new DrawingPool(() => { var worker = new FakeWorker(page => _draw(page)); lock (_started) _started.Add(worker); return worker; })
            { Limit = TimeSpan.FromMilliseconds(300), CancelGrace = TimeSpan.FromMilliseconds(100) };
    }

    public void Dispose() { _pool.Dispose(); File.Delete(_file); }

    /// <summary>Like a process: killing it ends whatever it was drawing with an error.</summary>
    sealed class FakeWorker(Func<PageDrawing, Task<byte[]>> draw) : IDrawingWorker
    {
        readonly TaskCompletionSource<byte[]> _killed = new();
        public bool Alive => !_killed.Task.IsCompleted;
        public async Task<byte[]> DrawAsync(PageDrawing page) => await await Task.WhenAny(draw(page), _killed.Task);
        public void Kill() => _killed.TrySetException(new EndOfStreamException());
    }

    static Task<byte[]> Never() => new TaskCompletionSource<byte[]>().Task;

    PageDrawing Page(int index) => new(_file, index) { Width = 100 };

    [Fact]
    public async Task PagesOneAfterAnotherUseTheSameWorker()
    {
        for (var i = 0; i < 5; i++) Assert.Equal(i, (await _pool.DrawAsync(Page(i), CancellationToken.None))[0]);
        Assert.Single(_started);
    }

    [Fact]
    public async Task APageThatNeverEndsCostsItsWorkerAndTheOthersAreDrawn()
    {
        _draw = page => page.Index == 1 ? Never() : Task.FromResult(new[] { (byte)page.Index });
        await _pool.DrawAsync(Page(0), CancellationToken.None);
        await Assert.ThrowsAsync<DrawingStuckException>(() => _pool.DrawAsync(Page(1), CancellationToken.None));
        Assert.False(_started[0].Alive);
        Assert.Equal(2, (await _pool.DrawAsync(Page(2), CancellationToken.None))[0]);

        // It is known by now: nobody waits for it again
        await Assert.ThrowsAsync<DrawingStuckException>(() => _pool.DrawAsync(Page(1), CancellationToken.None));
        Assert.Equal(2, _started.Count);

        // Another file in its place is another document
        _draw = page => Task.FromResult(new[] { (byte)page.Index });
        File.AppendAllText(_file, "\n");
        Assert.Equal(1, (await _pool.DrawAsync(Page(1), CancellationToken.None))[0]);
    }

    [Fact]
    public async Task ADocumentWithSeveralSuchPagesIsGivenUp()
    {
        _draw = _ => Never();
        for (var i = 0; i < 3; i++) await Assert.ThrowsAsync<DrawingStuckException>(() => _pool.DrawAsync(Page(i), CancellationToken.None));
        await Assert.ThrowsAsync<DrawingStuckException>(() => _pool.DrawAsync(Page(3), CancellationToken.None));
        Assert.Equal(3, _started.Count);
    }

    [Fact]
    public async Task AStuckPageDoesNotHoldUpTheRest()
    {
        _pool.Limit = TimeSpan.FromMinutes(1);
        using var cancel = new CancellationTokenSource();
        _draw = page => page.Index == 1 ? Never() : Task.FromResult(new[] { (byte)page.Index });
        var stuck = _pool.DrawAsync(Page(1), cancel.Token);
        Assert.Equal(2, (await _pool.DrawAsync(Page(2), CancellationToken.None))[0]);

        // Cancelling it answers at once, and its worker goes a moment later
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stuck);
        await Until(() => _pool.Running == 1);
        Assert.Single(_started, w => w.Alive);
    }

    [Fact]
    public async Task CancellingADrawingThatWorksKeepsItsWorker()
    {
        _pool.CancelGrace = TimeSpan.FromSeconds(10);
        var drawing = new TaskCompletionSource<byte[]>();
        _draw = _ => drawing.Task;
        using var cancel = new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _pool.DrawAsync(Page(0), cancel.Token));
        drawing.SetResult(new byte[1]);
        await Task.Delay(100);
        await _pool.DrawAsync(Page(1), CancellationToken.None);
        Assert.Single(_started);
        Assert.True(_started[0].Alive);
    }

    [Fact]
    public async Task AWorkerThatEndsByItselfIsReplacedOnceAndThenThePageIsToBlame()
    {
        var times = 0;
        _draw = _ => ++times == 1 ? throw new EndOfStreamException() : Task.FromResult(new byte[] { 9 });
        Assert.Equal(9, (await _pool.DrawAsync(Page(0), CancellationToken.None))[0]);
        Assert.Equal(2, _started.Count);

        _draw = _ => throw new EndOfStreamException();
        await Assert.ThrowsAsync<DrawingStuckException>(() => _pool.DrawAsync(Page(1), CancellationToken.None));
        Assert.Equal(0, _pool.Running);
    }

    [Fact]
    public async Task APageTheEngineRefusesDoesNotCostTheWorker()
    {
        _draw = _ => throw new DrawingRefusedException("dañado");
        await Assert.ThrowsAsync<DrawingRefusedException>(() => _pool.DrawAsync(Page(0), CancellationToken.None));
        await Assert.ThrowsAsync<DrawingRefusedException>(() => _pool.DrawAsync(Page(0), CancellationToken.None));
        Assert.Single(_started);
    }

    [Fact]
    public async Task AWorkerWithNothingToDoIsLetGo()
    {
        _pool.IdleTime = TimeSpan.FromMilliseconds(200);
        await _pool.DrawAsync(Page(0), CancellationToken.None);
        await Until(() => _pool.Running == 0);
        Assert.False(_started[0].Alive);
        Assert.Equal(1, (await _pool.DrawAsync(Page(1), CancellationToken.None))[0]);
    }

    [Fact]
    public async Task WhenTheProcessDoesNotStartThePageIsNotToBlame()
    {
        using var pool = new DrawingPool(() => throw new System.ComponentModel.Win32Exception(5));
        var error = await Assert.ThrowsAsync<DrawingUnavailableException>(() => pool.DrawAsync(Page(0), CancellationToken.None));
        Assert.IsNotType<DrawingStuckException>(error);
    }

    static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 250 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }

#if WINDOWS
    static DrawingProcess StartServer() => DrawingProcess.Start(Path.Combine(AppContext.BaseDirectory, "scrinium-server.exe"), DrawingProcess.Argument);

    [Fact]
    public async Task ARealProcessDrawsAndItsFileCanBeReplaced()
    {
        using var pool = new DrawingPool(StartServer);
        var png = await pool.DrawAsync(Page(0), CancellationToken.None);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        var jpeg = await pool.DrawAsync(new PageDrawing(_file, 0) { MaxSide = 80, Jpeg = true }, CancellationToken.None);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg[..2]);
        Assert.Null(await pool.DrawAsync(Page(7), CancellationToken.None));
        Assert.Equal(1, pool.Running);

        // The process still has the document loaded
        var other = _file + ".new";
        File.WriteAllText(other, "esto no es un PDF");
        File.Move(other, _file, overwrite: true);
        await Assert.ThrowsAsync<DrawingRefusedException>(() => pool.DrawAsync(Page(0), CancellationToken.None));
        File.Delete(_file);
        Assert.False(File.Exists(_file));
    }

    [Fact]
    public async Task ARealProcessEndsWhenItIsKilledAndWhenItsProgramIsGone()
    {
        var killed = StartServer();
        Assert.NotNull(await killed.DrawAsync(Page(0)));
        killed.Kill();
        Assert.False(killed.Alive);

        // Its input closed is what it sees when the program that opened it breaks
        using var orphan = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "scrinium-server.exe"), DrawingProcess.Argument)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true });
        orphan.StandardInput.Close();
        Assert.True(orphan.WaitForExit(10000));
    }
#endif
}
