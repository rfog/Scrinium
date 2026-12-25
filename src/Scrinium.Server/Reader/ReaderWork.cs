using Scrinium.Audio;
using System.Text.Json;
using Scrinium.Ai;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Search;

namespace Scrinium.Server.Reader;

/// <summary>
/// What was asked for an article (a PDF, a summary, a translation), kept in the database so a restart loses nothing. Two lanes, one job at a time each: the PDFs need only this computer; the
/// AI lane waits while the local model does not answer (the laptop that serves it may be asleep) and picks up on its own; it only goes to the cloud when the user turned on
/// the cloud fallback of the server («CloudFallback»), and then it does not wait.
/// </summary>
sealed class ReaderWork
{
    public const string Pdf = "pdf", Summary = "summary", Translate = "translate", Transcribe = "transcribe";
    const int MaxAttempts = 3;
    const int MinimumTextToSummarize = 200; // FeedSummarizer's limit
    internal const int MaxFileNameChars = 150;
    static readonly TimeSpan AiLook = TimeSpan.FromMinutes(1);

    readonly ServerContext _context;
    readonly ReaderService _reader;
    readonly SemaphoreSlim _aiWake = new(0), _pdfWake = new(0), _mediaWake = new(0);
    volatile bool _aiWaiting;

    public ReaderWork(ServerContext context, ReaderService reader)
    {
        _context = context;
        _reader = reader;
    }

    ReaderStore Store => _reader.Store;

    /// <summary>The AI lane has work and the model does not answer: it will try again by itself.</summary>
    public bool AiWaiting => _aiWaiting;

    public string BrowserPath()
    {
        var extra = _context.Machine.Extra;
        var configured = extra != null && extra.TryGetValue("Browser", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return ReaderPdf.FindBrowser(configured);
    }

    /// <summary>Queues it, unless the same thing is already on its way. A PDF keeps what the article looks like right now: its style, and the translation if it shows one or is about to.</summary>
    public void Add(long entryId, string kind)
    {
        var entry = Store.Entry(entryId) ?? throw new InvalidOperationException("El artículo ya no está.");
        var video = ReaderApi.IsVideo(entry);
        // Until its words come down, a video only has a description: a summary of that would pass for a summary of the video
        if (video && kind != Transcribe && entry.FullContent == null) throw new InvalidOperationException("Transcribe antes el vídeo: solo trae su descripción.");
        switch (kind)
        {
            case Transcribe:
                if (!video || YouTubeMedia.VideoId(entry.Link) == null) throw new InvalidOperationException("Solo se transcriben los vídeos de YouTube.");
                // A translation of the transcript would be lost with a new one: the old one is asked to be put away first
                if (entry.Translation != null) throw new InvalidOperationException("Este vídeo tiene una traducción de su transcripción; no se vuelve a transcribir.");
                Store.AddWork(entryId, kind, "", false, Now);
                Wake();
                break;
            case Pdf:
                if (BrowserPath() == null) throw new InvalidOperationException("Este equipo no tiene Edge, Chrome ni Chromium para generar PDF.");
                var translated = entry.Translation != null ? entry.ShowTranslated : Store.ActiveWork(entryId, Translate);
                Store.AddWork(entryId, kind, entry.EffectiveCss, translated, Now);
                Wake();
                break;
            case Summary:
            case Translate:
                Store.AddWork(entryId, kind, "", false, Now);
                Wake();
                break;
            default:
                throw new InvalidOperationException("No sé hacer eso.");
        }
    }

    public void Wake()
    {
        if (_aiWake.CurrentCount == 0) _aiWake.Release();
        if (_pdfWake.CurrentCount == 0) _pdfWake.Release();
        if (_mediaWake.CurrentCount == 0) _mediaWake.Release();
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public async Task RunAsync(CancellationToken ct)
    {
        // Whatever was being done when the service stopped goes back to its turn
        if (_reader.HasDatabase) Store.RestartInterruptedWork();
        await Task.WhenAll(AiLaneAsync(ct), PdfLaneAsync(ct), MediaLaneAsync(ct)).ConfigureAwait(false);
    }

    // ---- the AI lane ----

    async Task AiLaneAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var more = false;
            try { more = _reader.HasDatabase && await RunNextAiAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Lector: falló la cola de la IA", ex); }
            if (more) continue;
            try { await _aiWake.WaitAsync(AiLook, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One turn of the AI lane. True when it did something and there may be more.</summary>
    internal async Task<bool> RunNextAiAsync(CancellationToken ct)
    {
        var item = Store.NextWork(Summary, Translate);
        if (item == null) { _aiWaiting = false; return false; }
        if (!await ModelAnswersAsync(item.Kind, ct).ConfigureAwait(false)) { _aiWaiting = true; return false; }
        _aiWaiting = false;
        var entry = Store.Entry(item.EntryId);
        if (entry == null) return true; // gone with its feed: the row went with it
        Store.StartWork(item.Id);
        try
        {
            if (item.Kind == Summary) await SummarizeAsync(entry, ct).ConfigureAwait(false);
            else await TranslateAsync(entry, ct).ConfigureAwait(false);
            Store.FinishWork(item.Id, item.Kind == Summary ? "Inbox" : "");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Store.RetryWork(item.Id); throw; }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or LlmException or IOException)
        {
            Fail(item, ex.Message, ex is not InvalidOperationException { Source: "Reader" });
            return false; // what fails with the model answering may be passing: not straight away
        }
    }

    void Fail(WorkItem item, string message, bool mayPass)
    {
        var attempts = item.Attempts + 1;
        if (mayPass && attempts < MaxAttempts) Store.PostponeWork(item.Id, attempts, message);
        else Store.FailWork(item.Id, attempts, message);
        PlatformServices.Log.Warn("Lector: trabajo " + item.Kind + " del artículo " + item.EntryId + ": " + message);
    }

    // With the cloud fallback on there is nothing to wait for: the job itself goes to the cloud if LM Studio does not answer
    Task<bool> ModelAnswersAsync(string kind, CancellationToken ct) =>
        _context.CloudFallbackReady ? Task.FromResult(true) : AiClientFactory.LocalModelAnswersAsync(_context.Ai(), kind, ct);

    async Task SummarizeAsync(ReaderEntry entry, CancellationToken ct)
    {
        var source = ReaderService.ToFeedEntry(entry);
        // The feed brings too little: what is summarized is the article itself. It is used for the summary only: what is on screen, and any translation of it, stays as it is
        if (FeedSummaryPrompt.ToPlainText(source.ContentHtml).Length < MinimumTextToSummarize)
        {
            if (entry.FullContent != null || string.IsNullOrEmpty(entry.Link)) throw Final("Este artículo tiene muy poco texto para resumirlo.");
            source = source.WithContent(await new FullArticleFetcher(SafeWeb.Client).FetchAsync(entry.Link, ct).ConfigureAwait(false));
            if (FeedSummaryPrompt.ToPlainText(source.ContentHtml).Length < MinimumTextToSummarize) throw Final("Ni con el artículo completo hay texto para resumirlo.");
        }
        await RunJobAsync("feed-summary", "Resumir «" + entry.Title + "»", async job =>
        {
            var markdown = await new DocumentJobs(_context).SummarizeEntryAsync(source, job).ConfigureAwait(false);
            Store.SetSummary(entry.Id, markdown);
            return markdown;
        }, ct).ConfigureAwait(false);
    }

    static InvalidOperationException Final(string message) => new(message) { Source = "Reader" };

    async Task TranslateAsync(ReaderEntry entry, CancellationToken ct)
    {
        var source = ReaderService.ToFeedEntry(entry);
        await RunJobAsync("feed-translate", "Traducir «" + entry.Title + "»", async job =>
        {
            var translated = await new DocumentJobs(_context).TranslateEntryAsync(source, job).ConfigureAwait(false);
            Store.SetTranslation(entry.Id, translated.Title, translated.ContentHtml);
            return translated.ContentHtml;
        }, ct).ConfigureAwait(false);
    }

    // Through the same queue as the rest of the server's slow work: the engines are heavy and go one at a time
    async Task RunJobAsync(string kind, string title, Func<JobContext, Task<string>> work, CancellationToken ct)
    {
        var job = _context.Jobs.Enqueue(kind, title, work);
        try
        {
            while (true)
            {
                await Task.Delay(300, ct).ConfigureAwait(false);
                var now = _context.Jobs.Get(job.Id);
                if (now == null || now.State == JobStates.Done) return;
                if (now.State != "queued" && now.State != "running") throw new InvalidOperationException(string.IsNullOrEmpty(now.Error) ? "El trabajo no terminó." : now.Error);
            }
        }
        catch (OperationCanceledException) { _context.Jobs.Cancel(job.Id); throw; }
    }

    // ---- the lane of the videos: yt-dlp and Whisper, which need neither the model nor the browser ----

    async Task MediaLaneAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var more = false;
            try { more = _reader.HasDatabase && await RunNextMediaAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Lector: falló la cola de los vídeos", ex); }
            if (more) continue;
            try { await _mediaWake.WaitAsync(AiLook, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>For the tests: what turns a video into its words. By default yt-dlp and Whisper through <see cref="DocumentJobs"/>.</summary>
    internal Func<string, JobContext, Task<VideoText>> VideoTranscriber { get; set; }

    /// <summary>One turn of the lane of the videos. True when it did something and there may be more.</summary>
    internal async Task<bool> RunNextMediaAsync(CancellationToken ct)
    {
        var item = Store.NextWork(Transcribe);
        if (item == null) return false;
        var entry = Store.Entry(item.EntryId);
        if (entry == null) return true;
        var id = YouTubeMedia.VideoId(entry.Link);
        if (id == null) { Store.FailWork(item.Id, item.Attempts + 1, "Solo se transcriben los vídeos de YouTube."); return true; }
        Store.StartWork(item.Id);
        try
        {
            VideoText words = null;
            var mayPass = false;
            try
            {
                await RunJobAsync("video-transcribe", "Transcribir «" + entry.Title + "»", async job =>
                {
                    // The queue hands back only the message: whether it may pass is known here
                    try { words = await (VideoTranscriber ?? new DocumentJobs(_context).TranscribeVideoAsync)(id, job).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or HttpRequestException || (ex is TaskCanceledException && !job.Cancellation.IsCancellationRequested)) { mayPass = true; throw; }
                    return words.Source;
                }, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex) when (mayPass) { throw new IOException(ex.Message, ex); }
            if (words == null) throw new InvalidOperationException("El trabajo no terminó.");
            Store.SetFullContent(entry.Id, TranscriptHtml(words));
            Store.FinishWork(item.Id, "Transcrito con " + words.Source);
            PlatformServices.Log.Info("Lector: transcrito el vídeo del artículo " + entry.Id + " con " + words.Source);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Store.RetryWork(item.Id); throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            // What is missing on this computer will not pass by waiting; the network and YouTube may
            Fail(item, ex.Message, ex is IOException or TaskCanceledException);
            return false;
        }
    }

    /// <summary>The words of a video as the text of its article: a note saying where they come from, then a paragraph for each one.</summary>
    internal static string TranscriptHtml(VideoText words)
    {
        var html = new System.Text.StringBuilder("<p class=\"aq-transcript\"><em>Transcripción del vídeo, sacada de ").Append(System.Net.WebUtility.HtmlEncode(words.Source)).Append(".</em></p>").Append('\n');
        foreach (var paragraph in words.Text.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            html.Append("<p>").Append(System.Net.WebUtility.HtmlEncode(paragraph.Replace('\n', ' '))).Append("</p>").Append('\n');
        return html.ToString();
    }

    // ---- the PDF lane ----

    async Task PdfLaneAsync(CancellationToken ct)
    {
        IReaderPdfRenderer renderer = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var more = false;
                try
                {
                    if (_reader.HasDatabase && Store.NextPdf() != null)
                    {
                        renderer ??= NewRenderer();
                        more = await RunNextPdfAsync(renderer, ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { PlatformServices.Log.Warn("Lector: falló la cola de PDF", ex); }
                if (more) continue;
                // Nothing to print: the browser's memory goes back until the next one
                if (renderer != null) { await renderer.DisposeAsync().ConfigureAwait(false); renderer = null; }
                try { await _pdfWake.WaitAsync(AiLook, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
        finally { if (renderer != null) await renderer.DisposeAsync().ConfigureAwait(false); }
    }

    // Edge will not run under SYSTEM: a service with that account hands the work to the task that runs as a person. Anywhere else the browser is opened right here
    IReaderPdfRenderer NewRenderer()
    {
        var path = BrowserPath();
        if (path == null) return null;
        return OperatingSystem.IsWindows() && System.Security.Principal.WindowsIdentity.GetCurrent().IsSystem ? new TaskPdfRenderer(_context.DataDir) : new ReaderPdf(_context.DataDir, path);
    }

    /// <summary>One turn of the PDF lane. True when it did something and there may be more.</summary>
    internal async Task<bool> RunNextPdfAsync(IReaderPdfRenderer renderer, CancellationToken ct)
    {
        var item = Store.NextPdf();
        if (item == null) return false;
        var entry = Store.Entry(item.EntryId);
        if (entry == null) return true;
        if (renderer == null) { Store.FailWork(item.Id, item.Attempts + 1, "Este equipo no tiene Edge, Chrome ni Chromium para generar PDF."); return true; }
        if (item.Translated && entry.Translation == null) { Store.FailWork(item.Id, item.Attempts + 1, "La traducción que tenía que llevar no se pudo hacer."); return true; }
        Store.StartWork(item.Id);
        try
        {
            var shown = ReaderService.ToFeedEntry(entry, item.Translated);
            var profile = _reader.Profile();
            var html = ArticleHtmlBuilder.Build(shown.WithContent(FullArticleFetcher.Sanitize(shown.ContentHtml ?? "", shown.Link ?? "")), _context.Styles.PrintCss(profile.CssFile, item.Css), null);
            Directory.CreateDirectory(_context.InboxPath);
            var name = FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(shown));
            if (name.Length > MaxFileNameChars) name = name.Substring(0, MaxFileNameChars).TrimEnd();
            var target = FileOps.UniquePath(Path.Combine(_context.InboxPath, name + (item.Translated ? "_ES" : "") + ".pdf"), false);
            await renderer.RenderAsync(html, target, profile, entry.Link, ct).ConfigureAwait(false);
            _context.Created(target);
            try { await _context.Catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(target, target) }, false).ConfigureAwait(false); }
            catch (Exception ex) { PlatformServices.Log.Warn("Índice tras crear " + target, ex); }
            Store.MarkRead(new[] { entry.Id }, true); // as the apps do
            Store.FinishWork(item.Id, Path.GetFileName(target));
            PlatformServices.Log.Info("Lector: creado " + target);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Store.RetryWork(item.Id); throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or PuppeteerSharp.PuppeteerException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            Fail(item, "No se pudo generar el PDF: " + ex.Message, true);
            return false;
        }
    }
}
