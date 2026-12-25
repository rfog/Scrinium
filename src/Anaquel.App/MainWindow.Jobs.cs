using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Scrinium.Ai;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Indexing;

namespace Anaquel
{
    /// <summary>
    /// The core's document jobs (<see cref="DocumentJobs"/>) run in the background from the «En segundo plano» submenu: one selected file, the work queued behind any
    /// other job, progress in the status bar, and the result in the Inbox. The windows of «Resumir», «Traducir» and the like stay for what needs a review or a choice.
    /// </summary>
    public partial class MainWindow
    {
        readonly JobService _backgroundJobs = new JobService();
        DocumentJobs _documentJobs;
        DocumentJobs BackgroundDocumentJobs => _documentJobs ?? (_documentJobs = new DocumentJobs(new WindowsJobEnvironment(this)));

        int _jobsButtonQueued;

        /// <summary>The rail button takes the accent colour while something runs or waits, and its tooltip says how many.</summary>
        void InitJobsButton()
        {
            JobsButton.Click += (_, __) => JobsWindow.ShowSingle(this, _backgroundJobs);
            _backgroundJobs.Changed += () => { if (Interlocked.Exchange(ref _jobsButtonQueued, 1) == 0) Dispatcher.BeginInvoke(new Action(UpdateJobsButton), System.Windows.Threading.DispatcherPriority.Background); };
            UpdateJobsButton();
        }

        void UpdateJobsButton()
        {
            Interlocked.Exchange(ref _jobsButtonQueued, 0);
            var pending = _backgroundJobs.Pending;
            if (pending > 0) JobsIcon.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "MaterialDesign.Brush.Primary");
            else JobsIcon.ClearValue(System.Windows.Controls.Control.ForegroundProperty);
            JobsButton.ToolTip = "Trabajos: " + (pending == 0 ? "la cola del OCR y de lo que se hace en segundo plano; no hay nada pendiente"
                : pending == 1 ? "1 en marcha; verlo o cancelarlo" : pending + " en marcha o en espera; verlos o cancelarlos");
        }

        async Task StartBackgroundJobAsync(string kind)
        {
            var path = SelectedPaths().FirstOrDefault(File.Exists);
            if (path == null) { Status.Text = "Selecciona un fichero para el trabajo en segundo plano."; return; }
            JobInfo job;
            try { job = BackgroundDocumentJobs.Start(kind, path, null); }
            catch (InvalidOperationException ex) { Status.Text = ex.Message; return; }
            AppLog.Info("Trabajo en segundo plano: " + job.Title);
            Status.Text = job.Title + " (en segundo plano)…";
            await FollowBackgroundJobAsync(job.Id, job.Title, job.Version);
        }

        /// <param name="ended">When the job ends in any way.</param>
        async Task FollowBackgroundJobAsync(string id, string title, int version, Action<JobInfo> ended = null)
        {
            while (true)
            {
                var job = await _backgroundJobs.WaitForChangeAsync(id, version, TimeSpan.FromSeconds(30), CancellationToken.None);
                if (job == null) { ended?.Invoke(new JobInfo { Id = id, State = JobStates.Cancelled }); return; }
                if (job.Version == version && !job.Finish) continue; // still waiting its turn: nothing to say again
                version = job.Version;
                var finished = job.State == JobStates.Done || job.State == JobStates.Failed || job.State == JobStates.Cancelled;
                if (!finished)
                {
                    if (job.State == JobStates.Queued) continue;
                    Status.Text = title + ": " + job.Message + (job.Percent >= 0 ? " " + job.Percent + " %" : "");
                    continue;
                }

                Status.Text = job.State == JobStates.Done ? title + ": " + (job.Kind == "ocr-text" ? "hecho." : "hecho. Creado en el Inbox: " + job.Result)
                    : job.State == JobStates.Cancelled ? title + ": cancelado." : title + ": " + job.Error;
                AppLog.Info("Trabajo en segundo plano «" + title + "»: " + job.State + (job.State == JobStates.Failed ? " — " + job.Error : ""));
                ended?.Invoke(job);
                if (job.State == JobStates.Done && job.Kind != "ocr-text" && Directory.Exists(_current) && FileOps.IsSameOrInside(_current, Config.InboxPath)) _ = _list.RefreshAsync();
                if (job.State == JobStates.Done) RefreshTreeFolders(Config.InboxPath);
                return;
            }
        }

        /// <summary>What the core's jobs need of this Windows: its settings, its secret store, its index and its OCR.</summary>
        sealed class WindowsJobEnvironment : IJobEnvironment
        {
            readonly MainWindow _window;

            public WindowsJobEnvironment(MainWindow window) { _window = window; Ocr = new WindowsOcrEngine(window._ocr); }

            public JobService Jobs => _window._backgroundJobs;
            public string DataDir => Config.Dir;
            public string InboxPath => Config.InboxPath;
            public DocRelationStore Relations => DocRelations.Instance;
            public IndexCatalog Catalog => _window._index.Catalog;
            public AiSettings Ai() => _window._config.Ai;
            public Scrinium.Core.AudioSettings Audio() => _window._config.Audio;
            public string SummaryPrompt => _window._config.SummaryPrompt;
            public string TranslationPrompt => _window._config.TranslationPrompt;
            public IReadOnlyList<string> OcrLanguageKeys => _window._config.Ocr.ActiveKeys();
            public int OcrMaxPages => _window._config.Ocr.MaxPages;
            public string Secret(string provider) => _window._secrets.Get(AiSetup.SecretFor(provider));
            public IEnumerable<string> CalibrePaths() => CalibreLocations();
            public IOcrEngine Ocr { get; }
            public string Origin => "Windows";
            public IReadOnlyList<IndexDefinition> AskScope() => _window._index.Definitions(_window._config).Where(d => Directory.Exists(d.BaseRoot)).ToList();

            public void Created(string path) => _window.Dispatcher.BeginInvoke(new Action(() => CacheMirror.Copy(_window._config.CacheFolder, path, false)));
        }
    }
}
