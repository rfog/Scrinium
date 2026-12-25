using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using Scrinium.Remote;

namespace Scrinium.Server.Podcasts;

/// <summary>The web's view of the podcasts: everything under /api/v1/podcasts. The session and the anti-forgery header are checked before it gets here.</summary>
sealed class PodcastApi
{
    const string Base = "/api/v1/podcasts";
    const int Page = 100;

    readonly PodcastService _podcasts;
    readonly bool _canDownloadVideos;

    public PodcastApi(ServerContext context, bool canDownloadVideos)
    {
        _podcasts = context.Podcasts;
        _canDownloadVideos = canDownloadVideos;
    }

    public async Task<HttpResponse> HandleAsync(HttpRequest request)
    {
        var path = request.Path.Length >= Base.Length ? request.Path.Substring(Base.Length) : "";
        try
        {
            if (request.Method == "GET" && path == "/offline") return await OfflineAsync(request).ConfigureAwait(false);
            if (request.Method == "GET")
                return path switch
                {
                    "/state" => State(),
                    "/episodes" => Episodes(request),
                    "/episode" => EpisodeDetail(request),
                    "/audio" => Audio(request),
                    "/transcripts" => Transcripts(),
                    "/export" => Export(),
                    _ => HttpResponse.Error(404, "No encontrado."),
                };
            if (request.Method != "POST") return HttpResponse.Error(405, "Método no permitido.");
            if (path == "/import") return Import(request);

            using var body = JsonDocument.Parse(string.IsNullOrEmpty(request.Body) ? "{}" : request.Body);
            var json = body.RootElement;
            var store = _podcasts.Store;
            switch (path)
            {
                case "/subscribe":
                    var id = await _podcasts.SubscribeAsync(Text(json, "url"), CancellationToken.None).ConfigureAwait(false);
                    return HttpResponse.Json(new { id });
                case "/unsubscribe":
                    if (Number(json, "id") is not long gone) return HttpResponse.Error(400, "Falta el podcast.");
                    _podcasts.Unsubscribe(gone);
                    return Ok();
                case "/options":
                    if (Number(json, "id") is not long podcast) return HttpResponse.Error(400, "Falta el podcast.");
                    store.SetOptions(podcast, json.TryGetProperty("speed", out var s) && s.TryGetDouble(out var speed) ? (speed <= 0 ? 0 : PodcastService.ClampSpeed(speed)) : null,
                        json.TryGetProperty("autoQueue", out var q) && q.ValueKind is JsonValueKind.True or JsonValueKind.False ? q.GetBoolean() : null);
                    return Ok();
                case "/all-played":
                    if (Number(json, "id") is not long heard) return HttpResponse.Error(400, "Falta el podcast.");
                    store.MarkPodcastPlayed(heard);
                    return Ok();
                case "/settings":
                    if (json.TryGetProperty("speed", out var general) && general.TryGetDouble(out var generalSpeed)) _podcasts.Speed = generalSpeed;
                    if (json.TryGetProperty("hours", out var hours) && hours.TryGetInt32(out var h)) _podcasts.Hours = h;
                    return Ok();
                case "/refresh":
                    _podcasts.RefreshAllSoon();
                    return Ok();
                case "/progress":
                    if (Number(json, "id") is not long playing) return HttpResponse.Error(400, "Falta el episodio.");
                    store.SetProgress(playing, Double(json, "position"), Double(json, "duration"));
                    return Ok();
                case "/played":
                    if (Number(json, "id") is not long played) return HttpResponse.Error(400, "Falta el episodio.");
                    store.SetPlayed(played, Flag(json, "played", true));
                    return Ok();
                case "/queue":
                    if (Number(json, "id") is not long queued) return HttpResponse.Error(400, "Falta el episodio.");
                    if (store.Episode(queued) is not { } episode) return HttpResponse.Error(404, "El episodio ya no está.");
                    if (episode.State != PodcastStore.Ready && Text(json, "where") != "remove") return HttpResponse.Error(409, "Su audio todavía no está listo.");
                    store.Enqueue(queued, Text(json, "where"));
                    return Ok();
                case "/queue/move":
                    if (Number(json, "id") is not long moved) return HttpResponse.Error(400, "Falta el episodio.");
                    store.MoveInQueue(moved, Number(json, "by") is long by ? (int)by : 0);
                    return Ok();
                case "/queue/place":
                    if (Number(json, "id") is not long placed) return HttpResponse.Error(400, "Falta el episodio.");
                    if (store.Episode(placed) is not { } row) return HttpResponse.Error(404, "El episodio ya no está.");
                    if (row.State != PodcastStore.Ready) return HttpResponse.Error(409, "Su audio todavía no está listo.");
                    store.PlaceInQueue(placed, Number(json, "before"));
                    return Ok();
                case "/transcribe":
                    if (!_canDownloadVideos) return HttpResponse.Error(403, "Este servidor no puede escribir en el Inbox (AllowInbox).");
                    if (Number(json, "id") is not long toHear) return HttpResponse.Error(400, "Falta el episodio.");
                    _podcasts.Transcribe(toHear);
                    return Ok();
                case "/transcribe/cancel":
                    if (Number(json, "id") is not long unwanted) return HttpResponse.Error(400, "Falta el episodio.");
                    _podcasts.CancelTranscript(unwanted);
                    return Ok();
                case "/video":
                    if (!_canDownloadVideos) return HttpResponse.Error(403, "Este servidor no baja audio de vídeos (necesita poder escribir en su carpeta: AllowInbox).");
                    return HttpResponse.Json(new { id = _podcasts.AddVideo(Text(json, "url"), Text(json, "title")) });
                case "/video/retry":
                    if (Number(json, "id") is not long retried) return HttpResponse.Error(400, "Falta el episodio.");
                    _podcasts.RetryVideo(retried);
                    return Ok();
                case "/video/delete":
                    if (Number(json, "id") is not long deleted) return HttpResponse.Error(400, "Falta el episodio.");
                    _podcasts.DeleteVideo(deleted);
                    return Ok();
                default:
                    return HttpResponse.Error(404, "No encontrado.");
            }
        }
        catch (JsonException) { return HttpResponse.Error(400, "Petición mal formada."); }
        catch (InvalidOperationException ex) { return HttpResponse.Error(400, ex.Message); }
    }

    static HttpResponse Ok() => HttpResponse.Json(new { ok = true });

    static string Text(JsonElement json, string name) => json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long? Number(JsonElement json, string name) => json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
    static double Double(JsonElement json, string name) => json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) ? n : 0;
    static bool Flag(JsonElement json, string name, bool fallback) => json.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.True : fallback;

    static long Id(HttpRequest request) => long.TryParse(request.Q("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    HttpResponse State()
    {
        var store = _podcasts.HasDatabase ? _podcasts.Store : null;
        var podcasts = store?.Podcasts() ?? Array.Empty<Podcast>();
        return HttpResponse.Json(new
        {
            speed = store == null ? PodcastService.DefaultSpeed : _podcasts.Speed,
            hours = store == null ? PodcastService.DefaultHours : _podcasts.Hours,
            canVideos = _canDownloadVideos,
            canTranscribe = _canDownloadVideos && _podcasts.CanTranscribe,
            newCount = store?.CountNew() ?? 0,
            podcasts = podcasts.Select(p => new { id = p.Id, title = p.Title.Length > 0 ? p.Title : "(sin leer todavía)", author = p.Author, image = p.Image, link = p.Link, speed = p.Speed, autoQueue = p.AutoQueue, videos = p.IsVideos, unplayed = p.Unplayed, error = p.Error }),
            queue = (store?.Queue() ?? Array.Empty<Episode>()).Select(Item),
        });
    }

    object Item(Episode e) => new
    {
        id = e.Id, podcastId = e.PodcastId, podcast = e.PodcastTitle, title = e.Title, image = e.Image.Length > 0 ? e.Image : e.PodcastImage, duration = e.Duration, position = e.Position,
        published = e.Published, played = e.Played, queued = e.QueuePos != null, state = e.State, error = e.Error, video = e.VideoId != null, link = e.Link,
        transcript = e.Transcript, transcriptError = e.TranscriptError, transcriptProgress = e.Transcript == PodcastStore.Running ? _podcasts.TranscriptProgress(e.Id) : "",
        audio = e.VideoId != null ? (e.State == PodcastStore.Ready ? Base + "/audio?id=" + e.Id.ToString(CultureInfo.InvariantCulture) : "") : e.AudioUrl,
    };

    /// <summary>The transcriptions waiting and under way, for the page to follow them without asking for its lists again.</summary>
    HttpResponse Transcripts() => HttpResponse.Json(new
    {
        transcripts = (_podcasts.HasDatabase ? _podcasts.Store.Transcripts() : Array.Empty<Episode>())
            .Select(e => new { id = e.Id, state = e.Transcript, error = e.TranscriptError, progress = e.Transcript == PodcastStore.Running ? _podcasts.TranscriptProgress(e.Id) : "" }),
    });

    HttpResponse Episodes(HttpRequest request)
    {
        if (!_podcasts.HasDatabase) return HttpResponse.Json(new { episodes = Array.Empty<object>() });
        var offset = int.TryParse(request.Q("offset"), NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
        var list = long.TryParse(request.Q("podcast"), NumberStyles.None, CultureInfo.InvariantCulture, out var podcast)
            ? _podcasts.Store.OfPodcast(podcast, Page, offset)
            : _podcasts.Store.New(Page, offset);
        return HttpResponse.Json(new { episodes = list.Select(Item), more = list.Count == Page });
    }

    HttpResponse EpisodeDetail(HttpRequest request)
    {
        if (!_podcasts.HasDatabase || _podcasts.Store.Episode(Id(request)) is not { } episode) return HttpResponse.Error(404, "El episodio ya no está.");
        return HttpResponse.Json(new { episode = Item(episode), description = episode.Description });
    }

    /// <summary>The audio of a video, whole or by pieces: Safari asks for ranges and will not play, nor let the listener jump, without them.</summary>
    HttpResponse Audio(HttpRequest request)
    {
        if (!_podcasts.HasDatabase || _podcasts.Store.Episode(Id(request)) is not { } episode || _podcasts.AudioFile(episode) is not { } full) return HttpResponse.Error(404, "Este audio ya no está.");
        var length = new FileInfo(full).Length;
        long start = 0, end = length - 1;
        var partial = false;
        var range = request.Header("Range");
        if (range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && !range.Contains(','))
        {
            var spec = range.Substring(6).Split('-');
            if (spec.Length == 2)
            {
                if (spec[0].Length == 0 && long.TryParse(spec[1], out var suffix)) { start = Math.Max(0, length - suffix); partial = true; }
                else if (long.TryParse(spec[0], out var from))
                {
                    start = from;
                    if (spec[1].Length > 0 && long.TryParse(spec[1], out var to)) end = Math.Min(to, length - 1);
                    partial = true;
                }
            }
            if (partial && (start >= length || start > end))
            {
                var refused = HttpResponse.Error(416, "Rango no válido.");
                refused.Headers["Content-Range"] = "bytes */" + length;
                return refused;
            }
        }
        var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = start;
        var response = new HttpResponse { Status = partial ? 206 : 200, ContentType = "audio/mp4", BodyStream = stream, BodyLength = end - start + 1 };
        response.Headers["Accept-Ranges"] = "bytes";
        if (partial) response.Headers["Content-Range"] = "bytes " + start + "-" + end + "/" + length;
        return response;
    }

    /// <summary>
    /// The whole audio of an episode, for the page to keep on the phone and play without connection (away from home, without the VPN). It goes through here and not straight
    /// from the podcast's site because most of them do not allow a page of another site to read the file (CORS), only to play it. Nothing is kept on the server: it is passed on
    /// as it arrives. A video's audio is already here.
    /// </summary>
    async Task<HttpResponse> OfflineAsync(HttpRequest request)
    {
        if (!_podcasts.HasDatabase || _podcasts.Store.Episode(Id(request)) is not { } episode) return HttpResponse.Error(404, "El episodio ya no está.");
        if (episode.VideoId != null)
        {
            if (_podcasts.AudioFile(episode) is not { } full) return HttpResponse.Error(404, "Este audio ya no está.");
            return new HttpResponse { ContentType = "audio/mp4", BodyStream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), BodyLength = new FileInfo(full).Length };
        }
        if (!Uri.TryCreate(episode.AudioUrl, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
            return HttpResponse.Error(404, "El episodio no tiene una dirección de audio válida.");

        HttpResponseMessage answer;
        try { answer = await Scrinium.Core.SafeWeb.Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return HttpResponse.Error(502, "No se pudo bajar el audio de la web del podcast."); }
        if (!answer.IsSuccessStatusCode)
        {
            var status = (int)answer.StatusCode;
            answer.Dispose();
            return HttpResponse.Error(502, "La web del podcast respondió con el error " + status + ".");
        }
        var type = answer.Content.Headers.ContentType?.MediaType;
        if (string.IsNullOrEmpty(type) || !(type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) || type.StartsWith("video/", StringComparison.OrdinalIgnoreCase)))
            type = episode.AudioType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? episode.AudioType : "audio/mpeg"; // many hosts answer application/octet-stream
        var body = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var owned = new OwningStream(body, answer);
        if (answer.Content.Headers.ContentLength is long length && length > 0)
            return new HttpResponse { ContentType = type, BodyStream = owned, BodyLength = length };

        // Without a length the end is when the connection closes; the page cannot tell a cut from the end, so it compares with the duration it knows
        var streamed = new HttpResponse { ContentType = type };
        streamed.Writer = async target => { using (owned) await owned.CopyToAsync(target).ConfigureAwait(false); };
        return streamed;
    }

    /// <summary>The body of a remote answer that also closes the answer (and its connection) when it is closed.</summary>
    sealed class OwningStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => inner.ReadAsync(buffer, offset, count, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); owner.Dispose(); }
            base.Dispose(disposing);
        }
    }

    HttpResponse Import(HttpRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Body)) return HttpResponse.Error(400, "No llega ningún OPML (o es demasiado grande).");
        try
        {
            var result = _podcasts.Import(request.Body);
            if (result.Added + result.AlreadyThere == 0) return HttpResponse.Error(400, "El OPML no tiene ningún podcast.");
            return HttpResponse.Json(new { added = result.Added, already = result.AlreadyThere, marks = result.Marks });
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException) { return HttpResponse.Error(400, "El archivo no es un OPML válido."); }
    }

    HttpResponse Export()
    {
        var response = new HttpResponse { ContentType = "text/x-opml; charset=utf-8", Body = Encoding.UTF8.GetBytes(_podcasts.Export()) };
        response.Headers["Content-Disposition"] = "attachment; filename=\"Scrinium podcasts " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".opml\"";
        return response;
    }
}
