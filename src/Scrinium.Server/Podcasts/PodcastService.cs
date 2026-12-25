using System.Globalization;
using System.Net;
using System.Xml;
using System.Xml.Linq;
using Scrinium.Audio;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Feeds;

namespace Scrinium.Server.Podcasts;

/// <summary>
/// The podcasts of the server: it reads their feeds on its own every so often, keeps where each episode was left and the queue, and turns YouTube videos into audio episodes, one at a time,
/// in the background. The audio of the podcasts is played from where each one publishes it; only the videos' audio is kept here, and is deleted a week after being heard.
/// </summary>
sealed class PodcastService
{
    public const int DefaultHours = 2;
    public const double DefaultSpeed = 1.0;
    public const int KeepHeardVideosDays = 7;
    static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
    static readonly TimeSpan MaxWait = TimeSpan.FromHours(24);
    static readonly TimeSpan VideoRetry = TimeSpan.FromMinutes(10);
    const int MaxVideoAttempts = 3;

    readonly ServerContext _context;
    readonly Lazy<PodcastStore> _store;
    readonly HttpClient _http;
    readonly SemaphoreSlim _wake = new(0), _videoWake = new(0), _transcriptWake = new(0);
    long _lastCleanup;

    public PodcastService(ServerContext context)
    {
        _context = context;
        _store = new Lazy<PodcastStore>(() => new PodcastStore(Path.Combine(context.DataDir, "podcasts.db")));
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; Scrinium podcasts)");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/rss+xml, application/xml;q=0.9, text/xml;q=0.8, */*;q=0.5");
    }

    public PodcastStore Store => _store.Value;
    public bool HasDatabase => _store.IsValueCreated || File.Exists(Path.Combine(_context.DataDir, "podcasts.db"));
    public string AudioFolder => Path.Combine(_context.DataDir, "podcasts");
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>For the tests: what turns a video into an audio file. By default yt-dlp (and ffmpeg) through <see cref="DocumentJobs"/>.</summary>
    internal Func<string, string, JobContext, Task<VideoInfo>> VideoDownloader { get; set; }

    /// <summary>Tests put their own here.</summary>
    internal Func<EpisodeAudio, JobContext, Task<string>> EpisodeTranscriber { get; set; }

    // ---- settings ----

    public int Hours
    {
        get => int.TryParse(Store.Setting("refresh-hours"), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) && hours >= 1 ? Math.Min(hours, 168) : DefaultHours;
        set => Store.SetSetting("refresh-hours", Math.Clamp(value, 1, 168).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The speed of every podcast that has none of its own.</summary>
    public double Speed
    {
        get => double.TryParse(Store.Setting("speed"), NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) && speed is >= 0.5 and <= 3.5 ? speed : DefaultSpeed;
        set => Store.SetSetting("speed", ClampSpeed(value).ToString(CultureInfo.InvariantCulture));
    }

    public static double ClampSpeed(double speed) => Math.Round(Math.Clamp(speed, 0.5, 3.5), 2);

    // ---- subscriptions ----

    public sealed record ImportResult(int Added, int AlreadyThere, int Marks);

    /// <summary>
    /// The subscriptions of an OPML (Overcast's, or any other). Folders do not matter here. Overcast's extended export also lists episodes with whether they were played and where they
    /// were left: that is kept and applied when each feed is read for the first time.
    /// </summary>
    public ImportResult Import(string opml)
    {
        var document = LoadOpml(opml);
        int added = 0, already = 0;
        foreach (var (url, title) in Subscriptions(document))
            if (Store.AddPodcast(url, title)) added++; else already++;
        var marks = 0;
        foreach (var (feedUrl, audio, played, position) in OvercastMarks(document))
        {
            var podcast = Store.PodcastIdOf(feedUrl) is var id && id > 0 ? Store.Podcast(id) : null;
            if (podcast == null || podcast.Fetched) continue; // already read: what is here now counts more than an old export
            Store.AddImportMark(feedUrl, audio, played, position);
            marks++;
        }
        if (added > 0) _wake.Release();
        return new ImportResult(added, already, marks);
    }

    /// <summary>Episodes of Overcast's extended OPML: outlines of type «podcast-episode» inside the podcast's, with the address of the audio, «played» and «progress» (seconds).</summary>
    // Overcast's extended export lists every episode ever seen: far bigger than a list of feeds, so it is not read with the reader's OpmlFile and its limit
    static XDocument LoadOpml(string opml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 20L * 1024 * 1024, IgnoreComments = true };
        using var reader = XmlReader.Create(new StringReader(opml), settings);
        var document = XDocument.Load(reader);
        if (!string.Equals(document.Root?.Name.LocalName, "opml", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("El archivo no es un OPML.");
        return document;
    }

    static string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    /// <summary>Every outline with a feed address, whatever folder it is in.</summary>
    internal static IEnumerable<(string Url, string Title)> Subscriptions(XDocument document)
    {
        foreach (var outline in document.Descendants().Where(e => e.Name.LocalName == "outline" && Attr(e, "xmlUrl").Length > 0))
            if (Uri.TryCreate(Attr(outline, "xmlUrl"), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                yield return (uri.AbsoluteUri, Attr(outline, "title") is { Length: > 0 } title ? title : Attr(outline, "text"));
    }

    internal static IEnumerable<(string Feed, string Audio, bool Played, double Position)> OvercastMarks(XDocument document)
    {
        foreach (var podcast in document.Descendants().Where(e => e.Name.LocalName == "outline" && Attr(e, "xmlUrl").Length > 0))
            foreach (var episode in podcast.Elements().Where(e => e.Name.LocalName == "outline" && Attr(e, "enclosureUrl").Length > 0))
            {
                var position = double.TryParse(Attr(episode, "progress"), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && p > 0 ? p : 0;
                if (Uri.TryCreate(Attr(podcast, "xmlUrl"), UriKind.Absolute, out var feed))
                    yield return (feed.AbsoluteUri, Uri.TryCreate(Attr(episode, "enclosureUrl"), UriKind.Absolute, out var audio) ? audio.AbsoluteUri : Attr(episode, "enclosureUrl"), Attr(episode, "played") == "1", position);
            }
    }

    public string Export() => OpmlFile.Write(Store.Podcasts().Where(p => !p.IsVideos).Select(p => new OpmlFeed { Title = p.Title, Url = p.Url, HtmlUrl = p.Link, Folder = "" }), "Podcasts de Scrinium");

    /// <summary>Subscribes and reads it at once, so a wrong address says so now and not in two hours.</summary>
    public async Task<long> SubscribeAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("La dirección del podcast tiene que ser http o https.");
        var address = uri.AbsoluteUri;
        var isNew = Store.AddPodcast(address, "");
        var id = Store.PodcastIdOf(address);
        if (isNew)
        {
            var podcast = Store.Podcast(id);
            var error = await RefreshAsync(podcast, ct).ConfigureAwait(false);
            if (error != null)
            {
                Store.DeletePodcast(id);
                throw new InvalidOperationException(error);
            }
        }
        return id;
    }

    public void Unsubscribe(long id)
    {
        foreach (var file in Store.DeletePodcast(id)) DeleteFile(file);
    }

    public void RefreshAllSoon()
    {
        Store.CheckAllNow();
        _wake.Release();
    }

    // ---- the videos ----

    /// <summary>Queues the audio of a YouTube video: it is downloaded in the background and goes to the end of «A continuación» when ready.</summary>
    public long AddVideo(string link, string title)
    {
        var id = YouTubeMedia.VideoId(link) ?? throw new InvalidOperationException("Esa dirección no es la de un vídeo de YouTube.");
        var episode = Store.AddVideo(id, title, YouTubeMedia.WatchUrl(id));
        if (_videoWake.CurrentCount == 0) _videoWake.Release();
        return episode;
    }

    public void RetryVideo(long id)
    {
        Store.RetryVideo(id);
        if (_videoWake.CurrentCount == 0) _videoWake.Release();
    }

    public void DeleteVideo(long id) => DeleteFile(Store.DeleteVideo(id));

    /// <summary>The file of a video's audio, only if it is inside the folder of the podcasts (the path comes from the database, but is checked anyway).</summary>
    public string AudioFile(Episode episode)
    {
        if (episode?.File == null) return null;
        var folder = Path.GetFullPath(AudioFolder) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(AudioFolder, episode.File));
        return full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    void DeleteFile(string name)
    {
        if (string.IsNullOrEmpty(name)) return;
        var full = Path.GetFullPath(Path.Combine(AudioFolder, name));
        if (!full.StartsWith(Path.GetFullPath(AudioFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(full); } catch (IOException ex) { PlatformServices.Log.Warn("Podcasts: no se pudo borrar " + full + ": " + ex.Message); } catch (UnauthorizedAccessException) { }
    }

    // ---- running ----

    public async Task RunAsync(CancellationToken ct)
    {
        if (HasDatabase) Store.RestartInterrupted();
        await Task.WhenAll(FeedLoopAsync(ct), VideoLoopAsync(ct), TranscriptLoopAsync(ct)).ConfigureAwait(false);
    }

    async Task FeedLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (HasDatabase)
                {
                    await RefreshDueAsync(ct).ConfigureAwait(false);
                    if (Now - _lastCleanup > (long)TimeSpan.FromDays(1).TotalMilliseconds)
                    {
                        _lastCleanup = Now;
                        foreach (var file in Store.DeleteOldVideos(KeepHeardVideosDays)) DeleteFile(file);
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Podcasts: falló la lectura de los feeds", ex); }
            try { await _wake.WaitAsync(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task RefreshDueAsync(CancellationToken ct)
    {
        foreach (var podcast in Store.DuePodcasts(Now))
        {
            ct.ThrowIfCancellationRequested();
            await RefreshAsync(podcast, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Reads one feed. Null when it went well, or what went wrong (said without the address, which may carry a private token).</summary>
    async Task<string> RefreshAsync(Podcast podcast, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, podcast.Url);
            if (!string.IsNullOrEmpty(podcast.ETag)) request.Headers.TryAddWithoutValidation("If-None-Match", podcast.ETag);
            if (!string.IsNullOrEmpty(podcast.LastModified)) request.Headers.TryAddWithoutValidation("If-Modified-Since", podcast.LastModified);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var next = Now + (long)TimeSpan.FromHours(Hours).TotalMilliseconds;
            if (response.StatusCode == HttpStatusCode.NotModified && podcast.Fetched)
            {
                Store.FetchSucceeded(podcast.Id, podcast.ETag, podcast.LastModified, next);
                return null;
            }
            if (!response.IsSuccessStatusCode) return Failed(podcast, "El servidor del podcast respondió " + (int)response.StatusCode + ".");
            ParsedPodcast parsed;
            await using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false)) parsed = PodcastFeed.Parse(stream);
            Store.SetPodcastInfo(podcast.Id, podcast.Title.Length == 0 ? parsed.Title : "", parsed.Author, parsed.Image, parsed.Link);
            var added = Store.SaveEpisodes(podcast, parsed.Episodes);
            if (podcast.AutoQueue) foreach (var id in added) Store.Enqueue(id, "end");
            Store.FetchSucceeded(podcast.Id, response.Headers.ETag?.ToString(), response.Content.Headers.LastModified?.ToString("R"), next);
            if (added.Count > 0) PlatformServices.Log.Info("Podcasts: " + added.Count + " episodios nuevos de «" + Name(podcast, parsed) + "»");
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or XmlException or InvalidDataException)
        {
            return Failed(podcast, ex is XmlException or InvalidDataException ? "No es el feed de un podcast." : ex is TaskCanceledException ? "No respondió a tiempo." : "No se pudo leer el feed.");
        }
    }

    static string Name(Podcast podcast, ParsedPodcast parsed) => podcast.Title.Length > 0 ? podcast.Title : parsed.Title;

    string Failed(Podcast podcast, string error)
    {
        var wait = TimeSpan.FromHours(Math.Min(MaxWait.TotalHours, Hours * Math.Pow(2, Math.Min(podcast.FailCount, 4))));
        Store.FetchFailed(podcast.Id, error, Now + (long)wait.TotalMilliseconds);
        PlatformServices.Log.Warn("Podcasts: «" + (podcast.Title.Length > 0 ? podcast.Title : "podcast " + podcast.Id) + "»: " + error);
        return error;
    }

    // ---- transcriptions: one at a time, on a lane of their own, through the same queue of jobs as the rest of the heavy work ----

    readonly object _transcriptLock = new();
    long _transcribing;
    string _transcriptJob;

    public bool CanTranscribe => EpisodeTranscriber != null || new DocumentJobs(_context).CanTranscribe;

    public void Transcribe(long id)
    {
        var episode = Store.Episode(id) ?? throw new InvalidOperationException("El episodio ya no está.");
        if (episode.State != PodcastStore.Ready) throw new InvalidOperationException("Su audio todavía no está listo.");
        if (!CanTranscribe) throw new InvalidOperationException("Faltan ffmpeg o el modelo de Whisper en este equipo.");
        Store.AskTranscript(id);
        if (_transcriptWake.CurrentCount == 0) _transcriptWake.Release();
    }

    /// <summary>Takes it out of the queue, and stops it if it is under way.</summary>
    public void CancelTranscript(long id)
    {
        lock (_transcriptLock)
        {
            if (Store.Episode(id)?.Transcript == "done") return; // it ended meanwhile: the note is there
            Store.ForgetTranscript(id);
            if (_transcribing == id && _transcriptJob != null) _context.Jobs.Cancel(_transcriptJob);
        }
    }

    /// <summary>What it is doing, for the one under way («Transcribiendo… 40 %»).</summary>
    public string TranscriptProgress(long id)
    {
        string job;
        lock (_transcriptLock) { if (_transcribing != id || _transcriptJob == null) return ""; job = _transcriptJob; }
        var now = _context.Jobs.Get(job);
        if (now == null || now.State == JobStates.Queued) return "";
        return now.Percent >= 0 ? now.Message + " " + now.Percent.ToString(CultureInfo.InvariantCulture) + " %" : now.Message;
    }

    async Task TranscriptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var more = false;
            try { more = HasDatabase && await RunNextTranscriptAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Podcasts: falló la cola de las transcripciones", ex); }
            if (more) continue;
            try { await _transcriptWake.WaitAsync(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One episode's words. True when there was one to do: there may be more.</summary>
    internal async Task<bool> RunNextTranscriptAsync(CancellationToken ct)
    {
        var episode = Store.NextTranscript(Now);
        if (episode == null) return false;
        var mayPass = false;
        string note = null;
        try
        {
            string job;
            lock (_transcriptLock)
            {
                if (Store.Episode(episode.Id)?.Transcript != PodcastStore.Pending) return true; // cancelled just now
                Store.SetTranscript(episode.Id, PodcastStore.Running, "", episode.TranscriptAttempts);
                var audio = new EpisodeAudio(episode.Title, episode.PodcastTitle, episode.Link, episode.Published is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null,
                    episode.Description, episode.Duration, episode.AudioUrl, episode.VideoId);
                job = _context.Jobs.Enqueue("podcast-transcript", "Transcribir «" + episode.Title + "»", async context =>
                {
                    try { return note = await (EpisodeTranscriber ?? new DocumentJobs(_context).TranscribeEpisodeAsync)(audio, context).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or HttpRequestException || (ex is OperationCanceledException && !context.Cancellation.IsCancellationRequested))
                    {
                        mayPass = true;
                        // Never the client's own message: it may repeat the address, and a paid feed's carries a token
                        throw new IOException(ex is IOException ? ex.Message : "No se pudo bajar el audio de la web del podcast.");
                    }
                }).Id;
                (_transcribing, _transcriptJob) = (episode.Id, job);
            }
            try
            {
                while (true)
                {
                    await Task.Delay(300, ct).ConfigureAwait(false);
                    var now = _context.Jobs.Get(job);
                    if (now == null || now.State == JobStates.Done) break;
                    if (now.State != JobStates.Queued && now.State != JobStates.Running) throw new InvalidOperationException(string.IsNullOrEmpty(now.Error) ? "El trabajo no terminó." : now.Error);
                }
            }
            catch (OperationCanceledException) { _context.Jobs.Cancel(job); throw; }
            if (string.IsNullOrEmpty(note)) throw new InvalidOperationException("No quedó la transcripción.");
            Store.SetTranscript(episode.Id, "done");
            PlatformServices.Log.Info("Podcasts: transcrito «" + episode.Title + "»: " + note);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Store.RestartTranscripts(); throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var attempts = episode.TranscriptAttempts + 1;
            var final = !mayPass || attempts >= MaxVideoAttempts;
            Store.SetTranscript(episode.Id, final ? PodcastStore.Failed : PodcastStore.Pending, ex.Message, attempts, Now + (long)VideoRetry.TotalMilliseconds);
            PlatformServices.Log.Warn("Podcasts: transcribir «" + episode.Title + "»: " + ex.Message);
        }
        finally { lock (_transcriptLock) (_transcribing, _transcriptJob) = (0, null); }
        return true;
    }

    async Task VideoLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var more = false;
            try { more = HasDatabase && await RunNextVideoAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { PlatformServices.Log.Warn("Podcasts: falló la cola de los vídeos", ex); }
            if (more) continue;
            try { await _videoWake.WaitAsync(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One video's audio. True when it did something and there may be more.</summary>
    internal async Task<bool> RunNextVideoAsync(CancellationToken ct)
    {
        var episode = Store.NextVideo(Now);
        if (episode == null) return false;
        Store.StartVideo(episode.Id);
        var name = episode.Id.ToString(CultureInfo.InvariantCulture) + ".m4a";
        var target = Path.Combine(AudioFolder, name);
        var mayPass = false;
        try
        {
            VideoInfo info = null;
            var job = _context.Jobs.Enqueue("podcast-video", "Audio de «" + episode.Title + "»", async context =>
            {
                try { info = await (VideoDownloader ?? new DocumentJobs(_context).DownloadVideoAudioAsync)(episode.VideoId, target, context).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or HttpRequestException || (ex is TaskCanceledException && !context.Cancellation.IsCancellationRequested)) { mayPass = true; throw; }
                return name;
            });
            try
            {
                while (true)
                {
                    await Task.Delay(300, ct).ConfigureAwait(false);
                    var now = _context.Jobs.Get(job.Id);
                    if (now == null || now.State == JobStates.Done) break;
                    if (now.State != "queued" && now.State != "running") throw new InvalidOperationException(string.IsNullOrEmpty(now.Error) ? "El trabajo no terminó." : now.Error);
                }
            }
            catch (OperationCanceledException) { _context.Jobs.Cancel(job.Id); throw; }
            if (info == null || !File.Exists(target)) throw new InvalidOperationException("No quedó el audio del vídeo.");

            var description = info.Description.Length > 20000 ? info.Description.Substring(0, 20000) + "…" : info.Description;
            Store.VideoReady(episode.Id, info.Title, info.Channel, description, info.Thumbnail, info.DurationSeconds, info.Published?.ToUnixTimeMilliseconds(), name, "audio/mp4");
            Store.Enqueue(episode.Id, "end");
            PlatformServices.Log.Info("Podcasts: listo el audio del vídeo " + episode.VideoId);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Store.RestartInterrupted(); throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var attempts = episode.Attempts + 1;
            var final = !mayPass || attempts >= MaxVideoAttempts;
            Store.VideoFailed(episode.Id, attempts, ex.Message, Now + (long)VideoRetry.TotalMilliseconds, final);
            PlatformServices.Log.Warn("Podcasts: vídeo " + episode.VideoId + ": " + ex.Message);
            try { if (File.Exists(target)) File.Delete(target); } catch (IOException) { }
            return false;
        }
    }
}
