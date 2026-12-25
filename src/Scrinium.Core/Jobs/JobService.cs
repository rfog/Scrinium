using Scrinium.Core.Platform;

namespace Scrinium.Core;

public static class JobStates
{
    public const string Queued = "queued", Running = "running", Done = "done", Failed = "failed", Cancelled = "cancelled";
}

/// <summary>A snapshot of a job: plain data that crosses to any client.</summary>
public sealed class JobInfo
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string State { get; set; } = JobStates.Queued;

    /// <summary>The last thing the job reported ("Generando el resumen…").</summary>
    public string Message { get; set; } = "";

    /// <summary>0–100 when the job knows how far it is; -1 when it does not.</summary>
    public int Percent { get; set; } = -1;

    public string Created { get; set; } = "";
    public string Finished { get; set; } = "";

    /// <summary>What the job made (a document's name) when it is done.</summary>
    public string Result { get; set; } = "";
    public string Error { get; set; } = "";

    /// <summary>What the result cites (the documents of an answer), for a client to open them; null when it cites nothing.</summary>
    public List<JobLink> Links { get; set; }

    /// <summary>Counts every change of the job (state, message, percent): a client asks for what happened after the last number it saw.</summary>
    public int Version { get; set; }

    public bool Finish => State is JobStates.Done or JobStates.Failed or JobStates.Cancelled;

    /// <summary>How it is going, in one line for a person.</summary>
    public string Describe() => State switch
    {
        JobStates.Queued => "En espera",
        JobStates.Running => (Message.Length > 0 ? Message : "En marcha…") + (Percent >= 0 ? " " + Percent + " %" : ""),
        JobStates.Done => Result.Length > 0 ? "Hecho: " + Result : "Hecho",
        JobStates.Failed => "No se pudo: " + Error,
        _ => "Cancelado",
    };
}

/// <summary>
/// A document a result cites: a file of an index (which the web turns into an id of its own: its path never reaches a client) or an article of the reader.
/// </summary>
public sealed class JobLink
{
    public int Number { get; set; }
    public string Name { get; set; } = "";

    /// <summary>«file» or «article».</summary>
    public string Kind { get; set; } = "file";
    public string Index { get; set; } = "";
    public string Relative { get; set; } = "";
    public bool Inbox { get; set; }

    /// <summary>Filled in by the web for a file: the opaque id it opens it with.</summary>
    public string Id { get; set; }
    public string Extension { get; set; } = "";
    public long? EntryId { get; set; }
}

/// <summary>What a job's work sees: the cancellation, and a way to report.</summary>
public sealed class JobContext
{
    internal JobContext(CancellationToken token, Action<string, int> report) { Cancellation = token; _report = report; }
    readonly Action<string, int> _report;
    public CancellationToken Cancellation { get; }
    public void Report(string message, int percent = -1) => _report(message, percent);

    /// <summary>The documents the result will cite: kept with the job when it ends well.</summary>
    public List<JobLink> Links { get; set; }
}

/// <summary>
/// The queue of slow work (OCR, summaries, translations, transcriptions, captures): started by an id, followed by its state and messages, and cancellable.
/// The desktop apps and the server use the same one. Jobs run one at a time by default (the engines are heavy) in the order they arrived; finished ones are
/// kept (the last <see cref="KeepFinished"/>) so a client that comes back can read how they ended.
/// </summary>
public sealed class JobService
{
    sealed class Job
    {
        public JobInfo Info = new();
        public Func<JobContext, Task<string>> Work;
        public CancellationTokenSource Cancel = new();
        public Task Slot;
        public TaskCompletionSource<bool> Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public int KeepFinished { get; set; } = 100;

    /// <summary>A job was queued, reported, ended or was forgotten. Raised with the queue locked, on any thread: a listener only takes note and looks later.</summary>
    public event Action Changed;

    readonly object _gate = new();
    readonly SemaphoreSlim _slots;
    readonly Dictionary<string, Job> _jobs = new();
    readonly List<string> _order = new();

    public JobService(int concurrency = 1) { _slots = new SemaphoreSlim(Math.Max(1, concurrency)); }

    /// <summary>Queues the work and returns the job. <paramref name="work"/> returns what it made (a name, or empty); an exception fails the job with its message.</summary>
    public JobInfo Enqueue(string kind, string title, Func<JobContext, Task<string>> work)
    {
        var job = new Job { Work = work };
        job.Info.Id = Guid.NewGuid().ToString("N");
        job.Info.Kind = kind;
        job.Info.Title = title;
        job.Info.Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        lock (_gate)
        {
            _jobs[job.Info.Id] = job;
            _order.Add(job.Info.Id);
            Trim();
            Touch(job);
            // The place in the queue is taken here, in the order the jobs arrive: SemaphoreSlim serves its waiters first come, first served, whereas asking for the
            // slot from a pool thread let a later job overtake an earlier one
            job.Slot = _slots.WaitAsync(job.Cancel.Token);
        }
        _ = Task.Run(() => RunAsync(job));
        return Snapshot(job);
    }

    async Task RunAsync(Job job)
    {
        try
        {
            await job.Slot.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { Finish(job, JobStates.Cancelled, "", "Cancelado antes de empezar."); return; }

        try
        {
            job.Cancel.Token.ThrowIfCancellationRequested(); // its turn may come in the instant it is being cancelled
            lock (_gate) { if (job.Info.Finish) return; job.Info.State = JobStates.Running; Touch(job); }
            var context = new JobContext(job.Cancel.Token, (message, percent) =>
            {
                lock (_gate) { if (job.Info.Finish) return; job.Info.Message = message ?? ""; if (percent >= 0) job.Info.Percent = Math.Min(100, percent); Touch(job); }
            });
            var result = await job.Work(context).ConfigureAwait(false);
            lock (_gate) job.Info.Links = context.Links;
            Finish(job, JobStates.Done, result ?? "", "");
        }
        catch (OperationCanceledException) { Finish(job, JobStates.Cancelled, "", "Cancelado."); }
        catch (Exception ex)
        {
            PlatformServices.Log.Warn("Trabajo «" + job.Info.Title + "» (" + job.Info.Kind + ") falló", ex);
            Finish(job, JobStates.Failed, "", ex.Message);
        }
        finally { _slots.Release(); }
    }

    void Finish(Job job, string state, string result, string error)
    {
        lock (_gate)
        {
            if (job.Info.Finish) return;
            job.Info.State = state;
            job.Info.Result = result;
            job.Info.Error = state == JobStates.Cancelled || state == JobStates.Failed ? error : "";
            if (state == JobStates.Done) job.Info.Percent = 100;
            job.Info.Finished = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Touch(job);
        }
    }

    /// <summary>Wakes whoever waits on the job and numbers the change. Call with the lock held.</summary>
    void Touch(Job job)
    {
        job.Info.Version++;
        var old = job.Changed;
        job.Changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        old.TrySetResult(true);
        Changed?.Invoke();
    }

    void Trim()
    {
        var finished = _order.Where(id => _jobs[id].Info.Finish).ToList();
        for (var i = 0; i < finished.Count - KeepFinished; i++) { _jobs.Remove(finished[i]); _order.Remove(finished[i]); }
    }

    static JobInfo Snapshot(Job job) => new()
    {
        Id = job.Info.Id, Kind = job.Info.Kind, Title = job.Info.Title, State = job.Info.State, Message = job.Info.Message, Percent = job.Info.Percent,
        Created = job.Info.Created, Finished = job.Info.Finished, Result = job.Info.Result, Error = job.Info.Error, Version = job.Info.Version, Links = job.Info.Links,
    };

    public IReadOnlyList<JobInfo> List()
    {
        lock (_gate) return _order.Select(id => Snapshot(_jobs[id])).Reverse().ToList();
    }

    /// <summary>The queue as a person reads it: what runs, what waits in its order, and then what ended, the latest first.</summary>
    public IReadOnlyList<JobInfo> InTurn()
    {
        lock (_gate)
        {
            var all = _order.Select(id => Snapshot(_jobs[id])).ToList();
            return all.Where(job => job.State == JobStates.Running).Concat(all.Where(job => job.State == JobStates.Queued))
                .Concat(all.Where(job => job.Finish).OrderByDescending(job => job.Finished, StringComparer.Ordinal)).ToList();
        }
    }

    /// <summary>How many run or wait.</summary>
    public int Pending { get { lock (_gate) return _jobs.Values.Count(job => !job.Info.Finish); } }

    /// <summary>Cancels everything that runs or waits: the program is closing.</summary>
    public void CancelAll()
    {
        List<Job> pending;
        lock (_gate) pending = _order.Select(id => _jobs[id]).Where(job => !job.Info.Finish).ToList();
        pending.Reverse(); // what waits before what runs: ending the running one hands its place to the next
        foreach (var job in pending) job.Cancel.Cancel();
    }

    /// <summary>Takes the ended jobs off the list (what they made stays where it is).</summary>
    public void ForgetFinished()
    {
        lock (_gate)
        {
            foreach (var id in _order.Where(id => _jobs[id].Info.Finish).ToList()) { _jobs.Remove(id); _order.Remove(id); }
            Changed?.Invoke();
        }
    }

    public JobInfo Get(string id)
    {
        lock (_gate) return _jobs.TryGetValue(id ?? "", out var job) ? Snapshot(job) : null;
    }

    /// <summary>Cancels a queued or running job. False when there is no such job or it already ended.</summary>
    public bool Cancel(string id)
    {
        Job job;
        lock (_gate) { if (!_jobs.TryGetValue(id ?? "", out job) || job.Info.Finish) return false; }
        job.Cancel.Cancel();
        return true;
    }

    /// <summary>
    /// The job once it has changed after <paramref name="sinceVersion"/> (at once if it already has), or as it is when <paramref name="timeout"/> passes. Null when there is no
    /// such job. A client loops with the version it last saw: this is the long poll behind the progress stream.
    /// </summary>
    public async Task<JobInfo> WaitForChangeAsync(string id, int sinceVersion, TimeSpan timeout, CancellationToken ct)
    {
        Task changed;
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id ?? "", out var job)) return null;
            if (job.Info.Version > sinceVersion || job.Info.Finish) return Snapshot(job);
            changed = job.Changed.Task;
        }
        await Task.WhenAny(changed, Task.Delay(timeout, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return Get(id);
    }
}
