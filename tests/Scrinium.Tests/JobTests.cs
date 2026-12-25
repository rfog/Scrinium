using Scrinium.Core;
using Xunit;

namespace Scrinium.Core.Tests;

public sealed class JobTests
{
    static async Task<JobInfo> Finished(JobService jobs, string id)
    {
        var version = 0;
        for (var i = 0; i < 200; i++)
        {
            var info = await jobs.WaitForChangeAsync(id, version, TimeSpan.FromSeconds(5), default);
            if (info.Finish) return info;
            version = info.Version;
        }
        throw new TimeoutException();
    }

    [Fact]
    public async Task ADoneJobKeepsItsResultAndLastMessage()
    {
        var jobs = new JobService();
        var job = jobs.Enqueue("test", "Prueba", async ctx => { ctx.Report("a mitad", 50); await Task.Delay(10); return "hecho.md"; });
        var done = await Finished(jobs, job.Id);
        Assert.Equal(JobStates.Done, done.State);
        Assert.Equal("hecho.md", done.Result);
        Assert.Equal(100, done.Percent);
    }

    [Fact]
    public async Task TheQueueReadsInTurnAndCanBeEmptied()
    {
        var jobs = new JobService();
        var changes = 0;
        jobs.Changed += () => Interlocked.Increment(ref changes);
        var done = jobs.Enqueue("t", "primero", _ => Task.FromResult("a.pdf"));
        await Finished(jobs, done.Id);
        var started = new TaskCompletionSource();
        var running = jobs.Enqueue("t", "largo", async ctx => { ctx.Report("Página 3"); started.SetResult(); await Task.Delay(Timeout.Infinite, ctx.Cancellation); return ""; });
        await started.Task;
        var second = jobs.Enqueue("t", "segundo", _ => Task.FromResult(""));
        var third = jobs.Enqueue("t", "tercero", _ => Task.FromResult(""));
        Assert.Equal(new[] { "largo", "segundo", "tercero", "primero" }, jobs.InTurn().Select(job => job.Title));
        Assert.Equal(new[] { "Página 3", "En espera", "En espera", "Hecho: a.pdf" }, jobs.InTurn().Select(job => job.Describe()));
        Assert.Equal(3, jobs.Pending);
        jobs.CancelAll();
        foreach (var id in new[] { running.Id, second.Id, third.Id }) Assert.Equal(JobStates.Cancelled, (await Finished(jobs, id)).State);
        Assert.Equal(0, jobs.Pending);
        jobs.ForgetFinished();
        Assert.Empty(jobs.List());
        Assert.True(changes > 8);
    }

    [Fact]
    public async Task AFailingJobSaysWhy()
    {
        var jobs = new JobService();
        var job = jobs.Enqueue("test", "Falla", _ => throw new InvalidOperationException("sin modelo"));
        var done = await Finished(jobs, job.Id);
        Assert.Equal(JobStates.Failed, done.State);
        Assert.Equal("sin modelo", done.Error);
    }

    [Fact]
    public async Task JobsRunOneAtATimeInOrder()
    {
        var jobs = new JobService();
        var order = new List<string>();
        var first = jobs.Enqueue("t", "1", async _ => { order.Add("1 start"); await Task.Delay(80); order.Add("1 end"); return ""; });
        var second = jobs.Enqueue("t", "2", _ => { order.Add("2 start"); return Task.FromResult(""); });
        await Finished(jobs, first.Id); await Finished(jobs, second.Id);
        Assert.Equal(new[] { "1 start", "1 end", "2 start" }, order);
    }

    [Fact]
    public async Task ManyJobsQueuedAtOnceStartInTheOrderTheyArrived()
    {
        var jobs = new JobService();
        var started = new List<int>();
        var all = Enumerable.Range(0, 60).Select(i => jobs.Enqueue("t", "j" + i, _ => { lock (started) started.Add(i); return Task.FromResult(""); })).ToList();
        foreach (var job in all) await Finished(jobs, job.Id);
        Assert.Equal(Enumerable.Range(0, 60).ToList(), started);
    }

    [Fact]
    public async Task ARunningJobCanBeCancelledAndAQueuedOneNeverStarts()
    {
        var jobs = new JobService();
        var started = new TaskCompletionSource();
        var running = jobs.Enqueue("t", "largo", async ctx => { started.SetResult(); await Task.Delay(Timeout.Infinite, ctx.Cancellation); return ""; });
        var ran = false;
        var queued = jobs.Enqueue("t", "en cola", _ => { ran = true; return Task.FromResult(""); });
        await started.Task;
        Assert.True(jobs.Cancel(queued.Id));
        Assert.True(jobs.Cancel(running.Id));
        Assert.Equal(JobStates.Cancelled, (await Finished(jobs, running.Id)).State);
        Assert.Equal(JobStates.Cancelled, (await Finished(jobs, queued.Id)).State);
        Assert.False(ran);
        Assert.False(jobs.Cancel(running.Id)); // already over
        Assert.False(jobs.Cancel("no-existe"));
    }

    [Fact]
    public async Task WaitingReturnsAtOnceWhenSomethingChangedAndOtherwiseAtTheTimeout()
    {
        var jobs = new JobService();
        var gate = new TaskCompletionSource();
        var job = jobs.Enqueue("t", "x", async _ => { await gate.Task; return ""; });
        var seen = (await jobs.WaitForChangeAsync(job.Id, 0, TimeSpan.FromSeconds(5), default)).Version;
        await Task.Delay(100);
        var waited = await jobs.WaitForChangeAsync(job.Id, jobs.Get(job.Id).Version, TimeSpan.FromMilliseconds(150), default);
        Assert.False(waited.Finish); // timed out with the job as it was
        gate.SetResult();
        Assert.True((await Finished(jobs, job.Id)).Finish);
        Assert.Null(await jobs.WaitForChangeAsync("nada", 0, TimeSpan.FromMilliseconds(10), default));
        Assert.True(seen >= 1);
    }

    [Fact]
    public async Task OnlyTheLastFinishedJobsAreKept()
    {
        var jobs = new JobService { KeepFinished = 3 };
        string last = null;
        for (var i = 0; i < 6; i++) { last = jobs.Enqueue("t", "n" + i, _ => Task.FromResult("")).Id; await Finished(jobs, last); }
        jobs.Enqueue("t", "dispara el recorte", _ => Task.FromResult(""));
        Assert.True(jobs.List().Count <= 5);
        Assert.NotNull(jobs.Get(last));
    }
}
