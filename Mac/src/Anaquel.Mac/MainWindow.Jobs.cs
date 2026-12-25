using Avalonia.Controls;
using Avalonia.Threading;
using Scrinium.Ai;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Indexing;

namespace Anaquel.Mac;

/// <summary>
/// The core's document jobs (<see cref="DocumentJobs"/>) run in the background from the «En segundo plano» submenu: one selected file, the work queued behind any other job,
/// progress in the status bar, and the result in the Inbox. The windows of «Resumir», «Traducir» and the like stay for what needs a review or a choice.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly JobService _backgroundJobs = new();
    private DocumentJobs? _documentJobs;
    private DocumentJobs BackgroundDocumentJobs => _documentJobs ??= new DocumentJobs(new MacJobEnvironment(this));

    private async Task StartBackgroundJobAsync(string kind)
    {
        var path = GetSelectedCopyPaths().FirstOrDefault(File.Exists);
        if (path is null) { _status.Text = "Selecciona un fichero para el trabajo en segundo plano."; return; }
        if (!await CanReadManagedSourceAsync(path)) { _status.Text = "Lectura cloud no autorizada para «" + Path.GetFileName(path) + "»."; return; }
        JobInfo job;
        try { job = BackgroundDocumentJobs.Start(kind, path, null); }
        catch (InvalidOperationException ex) { _status.Text = ex.Message; return; }
        _status.Text = job.Title + " (en segundo plano)…";
        _ = FollowBackgroundJobAsync(job.Id, job.Title, job.Version);
    }

    private readonly Button _jobsButton = new() { Content = "Trabajos" };
    private int _jobsButtonQueued;

    /// <summary>The rail button lights up while something runs or waits, and its tooltip says how many.</summary>
    private void InitJobsButton()
    {
        _jobsButton.Click += (_, _) => JobsWindow.ShowSingle(this, _backgroundJobs);
        _backgroundJobs.Changed += () => { if (Interlocked.Exchange(ref _jobsButtonQueued, 1) == 0) Dispatcher.UIThread.Post(UpdateJobsButton, DispatcherPriority.Background); };
        UpdateJobsButton();
    }

    private void UpdateJobsButton()
    {
        Interlocked.Exchange(ref _jobsButtonQueued, 0);
        var pending = _backgroundJobs.Pending;
        _jobsButton.Classes.Set(MacIcons.OnClass, pending > 0);
        MacIcons.Describe(_jobsButton, pending == 0 ? "La cola del OCR y de lo que se hace en segundo plano: no hay nada pendiente"
            : pending == 1 ? "1 trabajo en marcha: verlo o cancelarlo" : pending + " trabajos en marcha o en espera: verlos o cancelarlos");
    }

    /// <param name="ended">In the window's thread, when the job ends in any way.</param>
    private async Task FollowBackgroundJobAsync(string id, string title, int version, Action<JobInfo>? ended = null)
    {
        while (true)
        {
            var job = await _backgroundJobs.WaitForChangeAsync(id, version, TimeSpan.FromSeconds(30), CancellationToken.None);
            if (job is null) { Dispatcher.UIThread.Post(() => ended?.Invoke(new JobInfo { Id = id, State = JobStates.Cancelled })); return; }
            if (job.Version == version && !job.Finish) continue; // still waiting its turn: nothing to say again
            version = job.Version;
            var finished = job.State is JobStates.Done or JobStates.Failed or JobStates.Cancelled;
            Dispatcher.UIThread.Post(() =>
            {
                if (!finished)
                {
                    if (job.State == JobStates.Queued) return;
                    _status.Text = title + ": " + job.Message + (job.Percent >= 0 ? " " + job.Percent + " %" : "");
                    return;
                }
                _status.Text = job.State == JobStates.Done ? title + ": " + (job.Kind == "ocr-text" ? "hecho." : "hecho. Creado en Inbox: " + job.Result)
                    : job.State == JobStates.Cancelled ? title + ": cancelado." : title + ": " + job.Error;
                MacAppLog.Info("Trabajo «" + title + "»: " + job.Describe());
                ended?.Invoke(job);
                if (job.State == JobStates.Done && job.Kind != "ocr-text") ShowNewInInbox(); // read text writes nothing until it is reviewed
            });
            if (finished) return;
        }
    }

    /// <summary>What the core's jobs need of this Mac: its settings, its Keychain, its index and Vision.</summary>
    private sealed class MacJobEnvironment : IJobEnvironment
    {
        private readonly MainWindow _window;
        public MacJobEnvironment(MainWindow window) { _window = window; Ocr = new MacVisionOcrEngine(window._ocrProvider); }

        public JobService Jobs => _window._backgroundJobs;
        public string DataDir => _window._dataDirectory;
        public string InboxPath => _window._inboxDirectory;
        public DocRelationStore Relations => _window.Relations;
        public IndexCatalog Catalog => _window.Catalog;
        public AiSettings Ai() => _window.ToAiSettings();
        public Scrinium.Core.AudioSettings Audio()
        {
            var mac = _window._config.Audio;
            return new Scrinium.Core.AudioSettings
            {
                Language = mac.Language, WhisperModelFile = mac.WhisperModelFile, ToolsFolder = mac.ToolsFolder, UseWhisperGpu = mac.UseWhisperGpu,
                Summarize = mac.SummarizeNotes, SummaryPrompt = string.IsNullOrWhiteSpace(mac.SummaryPrompt) ? null : mac.SummaryPrompt,
            };
        }
        public string SummaryPrompt => _window._config.AiSummaryPrompt;
        public string TranslationPrompt => _window._config.AiTranslationPrompt;
        public IReadOnlyList<string> OcrLanguageKeys => MacOcrLanguages.Effective(_window._config.OcrActive, _window._config.OcrSpanish, _window._config.OcrEnglish, _window._config.OcrFrench);
        public int OcrMaxPages => _window._config.OcrMaxPages;
        public string Secret(string provider) => _window._aiSecrets.Get(provider);
        public IEnumerable<string> CalibrePaths() => new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") }
            .Select(folder => Path.Combine(folder, "calibre.app", "Contents", "MacOS", "ebook-convert"));
        public IOcrEngine Ocr { get; }
        public string Origin => "Mac";
        public IReadOnlyList<IndexDefinition> AskScope() => _window.GetSearchIndexDefinitions().ToList();
        public void Created(string path) => Dispatcher.UIThread.Post(() => _window.MirrorGeneratedFile(path));
    }
}
