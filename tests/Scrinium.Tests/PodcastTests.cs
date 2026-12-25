using System.Net;
using System.Text;
using System.Text.Json;
using Scrinium.Audio;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Remote;
using Scrinium.Server;
using Scrinium.Server.Podcasts;
using Xunit;

namespace Scrinium.Core.Tests;

[Collection("server")]
public sealed class PodcastTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-podcasts-" + Guid.NewGuid().ToString("N"));
    readonly List<HttpListener> _listeners = new();

    public void Dispose()
    {
        foreach (var listener in _listeners) { try { listener.Stop(); } catch (ObjectDisposedException) { } }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    static string Item(string guid, string title, int daysAgo, string audio, string duration = "1:02:03") =>
        "<item><guid>" + guid + "</guid><title>" + title + "</title><pubDate>" + DateTimeOffset.UtcNow.AddDays(-daysAgo).ToString("R") + "</pubDate>" +
        "<description>&lt;p&gt;Notas &lt;b&gt;con&lt;/b&gt; formato&lt;/p&gt;&lt;script&gt;x&lt;/script&gt;</description><enclosure url=\"" + audio + "\" type=\"audio/mpeg\" length=\"1\"/>" +
        "<itunes:duration>" + duration + "</itunes:duration></item>";

    static string Feed(params string[] items) =>
        "<?xml version=\"1.0\"?><rss version=\"2.0\" xmlns:itunes=\"http://www.itunes.com/dtds/podcast-1.0.dtd\"><channel><title>Mi podcast</title><itunes:author>Alguien</itunes:author>" +
        "<itunes:image href=\"https://example.com/p.jpg\"/><link>https://example.com/</link>" + string.Concat(items) + "<item><title>Sin audio</title></item></channel></rss>";

    string Serve(Func<string> feed)
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _listeners.Add(listener);
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch (Exception) { return; }
                try { var bytes = Encoding.UTF8.GetBytes(feed()); c.Response.ContentType = "application/rss+xml"; c.Response.OutputStream.Write(bytes); } catch (Exception) { }
                try { c.Response.Close(); } catch (Exception) { }
            }
        });
        return $"http://127.0.0.1:{port}/feed.xml";
    }

    ServerContext NewContext()
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), "{\"Web\":{\"Enabled\":true,\"AllowInbox\":true}}");
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        return new ServerContext(data);
    }

    static async Task<(int Status, JsonElement Json)> Call(ServerContext context, string path, string body = null, string query = "")
    {
        var request = new HttpRequest { Method = body == null ? "GET" : "POST", Path = "/api/v1/podcasts" + path, Body = body };
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries)) { var parts = pair.Split('='); request.Query[parts[0]] = parts[1]; }
        var response = await new PodcastApi(context, true).HandleAsync(request);
        var text = response.BodyStream != null ? "{}" : Encoding.UTF8.GetString(response.Body);
        response.BodyStream?.Dispose();
        return (response.Status, JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public void TheFeedGivesItsEpisodesWithAudioAndTheirNotesAsText()
    {
        var parsed = PodcastFeed.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Feed(Item("a", "Uno", 1, "https://cdn.example/1.mp3")))));
        Assert.Equal("Mi podcast", parsed.Title);
        Assert.Equal("Alguien", parsed.Author);
        Assert.Equal("https://example.com/p.jpg", parsed.Image);
        var episode = Assert.Single(parsed.Episodes); // the item without an enclosure is not an episode
        Assert.Equal(3723, episode.Duration);
        Assert.Equal("https://cdn.example/1.mp3", episode.AudioUrl);
        Assert.Equal("Notas con formato\nx", episode.Description.Replace("\n\n", "\n"));
        Assert.NotNull(episode.Published);

        Assert.Equal(90, PodcastFeed.Duration("90"));
        Assert.Equal(62 * 60 + 3, PodcastFeed.Duration("62:03"));
        Assert.Equal(0, PodcastFeed.Duration("una hora"));
        Assert.Equal(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.FromHours(-5)), PodcastFeed.Date("Thu, 05 Nov 2026 10:00:00 EST"));
        Assert.Equal(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.FromHours(1)), PodcastFeed.Date("5 Nov 2026 10:00:00 +0100"));
    }

    [Fact]
    public async Task ANewSubscriptionBringsOnlyItsLatestEpisodeUnplayedAndThenWhatIsNew()
    {
        var items = new List<string> { Item("a", "Viejo", 10, "https://cdn.example/a.mp3"), Item("b", "Reciente", 1, "https://cdn.example/b.mp3") };
        var url = Serve(() => Feed(items.ToArray()));
        var context = NewContext();

        var (status, json) = await Call(context, "/subscribe", "{\"url\":\"" + url + "\"}");
        Assert.Equal(200, status);
        var podcast = json.GetProperty("id").GetInt64();
        context.Podcasts.Store.SetOptions(podcast, null, true);

        var news = context.Podcasts.Store.New(10, 0);
        Assert.Equal("Reciente", Assert.Single(news).Title);

        items.Add(Item("c", "Nuevo", 0, "https://cdn.example/c.mp3"));
        context.Podcasts.RefreshAllSoon();
        await context.Podcasts.RefreshDueAsync(default);
        Assert.Equal("Nuevo", Assert.Single(context.Podcasts.Store.Queue()).Title); // «los nuevos, a la cola»
        Assert.Equal(new[] { "Reciente" }, context.Podcasts.Store.New(10, 0).Select(e => e.Title).ToArray()); // what is queued is no longer «new»
        Assert.Equal(1, context.Podcasts.Store.CountNew());

        var (_, state) = await Call(context, "/state");
        Assert.Equal("Mi podcast", state.GetProperty("podcasts")[0].GetProperty("title").GetString());

        // A wrong address says so at once and leaves nothing behind
        var (refused, error) = await Call(context, "/subscribe", "{\"url\":\"" + Serve(() => "<html>no</html>") + "\"}");
        Assert.Equal(400, refused);
        Assert.Contains("podcast", error.GetProperty("error").GetString());
        Assert.Single(context.Podcasts.Store.Podcasts());
    }

    [Fact]
    public async Task OvercastsOpmlBringsTheSubscriptionsAndWhatWasAlreadyHeard()
    {
        var url = Serve(() => Feed(Item("a", "Oído", 3, "https://cdn.example/a.mp3"), Item("b", "A medias", 2, "https://cdn.example/b.mp3"), Item("c", "Sin tocar", 1, "https://cdn.example/c.mp3")));
        var opml = "<?xml version=\"1.0\"?><opml version=\"1.0\"><head><title>Overcast Podcast Subscriptions</title></head><body><outline text=\"feeds\">" +
                   "<outline type=\"rss\" text=\"Mi podcast\" title=\"Mi podcast\" xmlUrl=\"" + url + "\">" +
                   "<outline type=\"podcast-episode\" title=\"Oído\" enclosureUrl=\"https://cdn.example/a.mp3\" played=\"1\"/>" +
                   "<outline type=\"podcast-episode\" title=\"A medias\" enclosureUrl=\"https://cdn.example/b.mp3\" played=\"0\" progress=\"600\"/>" +
                   "<outline type=\"podcast-episode\" title=\"Sin tocar\" enclosureUrl=\"https://cdn.example/c.mp3\" played=\"0\"/>" +
                   "</outline></outline><outline text=\"playlists\"><outline type=\"podcast-playlist\" title=\"Todo\"/></outline></body></opml>";
        var context = NewContext();
        var request = new HttpRequest { Method = "POST", Path = "/api/v1/podcasts/import", Body = opml };
        var response = await new PodcastApi(context, true).HandleAsync(request);
        var result = JsonDocument.Parse(Encoding.UTF8.GetString(response.Body)).RootElement;
        Assert.Equal(200, response.Status);
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(3, result.GetProperty("marks").GetInt32());

        await context.Podcasts.RefreshDueAsync(default);
        var news = context.Podcasts.Store.New(10, 0);
        Assert.Equal(new[] { "Sin tocar", "A medias" }, news.Select(e => e.Title).ToArray());
        Assert.Equal(600, news.Single(e => e.Title == "A medias").Position);
        Assert.Equal("Mi podcast", context.Podcasts.Store.Podcasts().Single().Title);
    }

    [Fact]
    public async Task TheQueueKeepsItsOrderAndWhatIsHeardLeavesIt()
    {
        var url = Serve(() => Feed(Item("a", "A", 3, "https://cdn.example/a.mp3"), Item("b", "B", 2, "https://cdn.example/b.mp3"), Item("c", "C", 1, "https://cdn.example/c.mp3")));
        var context = NewContext();
        await Call(context, "/subscribe", "{\"url\":\"" + url + "\"}");
        var store = context.Podcasts.Store;
        var id = store.OfPodcast(store.Podcasts().Single().Id, 10, 0).ToDictionary(e => e.Title, e => e.Id);

        await Call(context, "/queue", "{\"id\":" + id["A"] + ",\"where\":\"end\"}");
        await Call(context, "/queue", "{\"id\":" + id["B"] + ",\"where\":\"end\"}");
        await Call(context, "/queue", "{\"id\":" + id["C"] + ",\"where\":\"next\"}");
        Assert.Equal("ACB", string.Concat(store.Queue().Select(e => e.Title)));
        Assert.False(store.Episode(id["A"]).Played); // what is queued is meant to be heard
        Assert.Empty(store.New(10, 0)); // and it leaves «Nuevos»
        await Call(context, "/queue", "{\"id\":" + id["B"] + ",\"where\":\"remove\"}");
        Assert.Equal("B", Assert.Single(store.New(10, 0)).Title); // out of the queue unheard: back in «Nuevos»
        await Call(context, "/queue", "{\"id\":" + id["B"] + ",\"where\":\"end\"}");

        await Call(context, "/queue/move", "{\"id\":" + id["B"] + ",\"by\":-1}");
        Assert.Equal("ABC", string.Concat(store.Queue().Select(e => e.Title)));
        // dragged: before another one, to the end, and back
        await Call(context, "/queue/place", "{\"id\":" + id["C"] + ",\"before\":" + id["A"] + "}");
        Assert.Equal("CAB", string.Concat(store.Queue().Select(e => e.Title)));
        await Call(context, "/queue/place", "{\"id\":" + id["C"] + ",\"before\":null}");
        Assert.Equal("ABC", string.Concat(store.Queue().Select(e => e.Title)));
        // «Escuchado» undone: back where it was, with the one that followed it
        await Call(context, "/played", "{\"id\":" + id["B"] + ",\"played\":true}");
        await Call(context, "/queue/place", "{\"id\":" + id["B"] + ",\"before\":" + id["C"] + "}");
        Assert.Equal("ABC", string.Concat(store.Queue().Select(e => e.Title)));
        Assert.False(store.Episode(id["B"]).Played);
        await Call(context, "/queue", "{\"id\":" + id["C"] + ",\"where\":\"top\"}");
        Assert.Equal("CAB", string.Concat(store.Queue().Select(e => e.Title)));

        await Call(context, "/progress", "{\"id\":" + id["C"] + ",\"position\":125.5,\"duration\":3000}");
        Assert.Equal(125.5, store.Episode(id["C"]).Position);
        await Call(context, "/played", "{\"id\":" + id["C"] + ",\"played\":true}");
        Assert.Equal("AB", string.Concat(store.Queue().Select(e => e.Title)));
        Assert.Equal(0, store.Episode(id["C"]).Position);

        await Call(context, "/options", "{\"id\":" + store.Podcasts().Single().Id + ",\"speed\":1.8}");
        Assert.Equal(1.8, store.Podcasts().Single().Speed);
        await Call(context, "/settings", "{\"speed\":9}");
        Assert.Equal(3.5, context.Podcasts.Speed);
    }

    [Fact]
    public async Task AVideosAudioIsDownloadedInTheBackgroundQueuedAndServedInPieces()
    {
        var context = NewContext();
        var (status, json) = await Call(context, "/video", "{\"url\":\"https://youtu.be/dQw4w9WgXcQ\",\"title\":\"Un vídeo\"}");
        Assert.Equal(200, status);
        var id = json.GetProperty("id").GetInt64();
        Assert.Equal(id, (await Call(context, "/video", "{\"url\":\"https://www.youtube.com/watch?v=dQw4w9WgXcQ\"}")).Json.GetProperty("id").GetInt64()); // not twice
        Assert.Equal(400, (await Call(context, "/video", "{\"url\":\"https://example.com/watch?v=dQw4w9WgXcQ\"}")).Status);
        Assert.Equal(409, (await Call(context, "/queue", "{\"id\":" + id + ",\"where\":\"end\"}")).Status); // not ready yet

        string asked = null;
        context.Podcasts.VideoDownloader = (video, target, job) =>
        {
            asked = video;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray());
            return Task.FromResult(new VideoInfo("Título real", "es", 61, Array.Empty<string>(), "Canal", "https://i.ytimg.com/x.jpg", "Descripción", DateTimeOffset.UtcNow));
        };
        Assert.True(await context.Podcasts.RunNextVideoAsync(default));
        Assert.Equal("dQw4w9WgXcQ", asked);
        var episode = context.Podcasts.Store.Episode(id);
        Assert.Equal("ready", episode.State);
        Assert.Equal("Título real · Canal", episode.Title);
        Assert.Equal(id, Assert.Single(context.Podcasts.Store.Queue()).Id);

        var request = new HttpRequest { Method = "GET", Path = "/api/v1/podcasts/audio" };
        request.Query["id"] = id.ToString();
        request.Headers["Range"] = "bytes=100-199";
        var response = await new PodcastApi(context, true).HandleAsync(request);
        Assert.Equal(206, response.Status);
        Assert.Equal("bytes 100-199/1000", response.Headers["Content-Range"]);
        Assert.Equal(100, response.BodyLength);
        var first = response.BodyStream.ReadByte();
        response.BodyStream.Dispose();
        Assert.Equal(100, first);

        await Call(context, "/video/delete", "{\"id\":" + id + "}");
        Assert.Null(context.Podcasts.Store.Episode(id));
        Assert.Empty(Directory.GetFiles(context.Podcasts.AudioFolder));
    }

    [Fact]
    public async Task AVideoThatCannotBeDownloadedSaysWhyAndANetworkProblemWaits()
    {
        var context = NewContext();
        var id = (await Call(context, "/video", "{\"url\":\"https://youtu.be/dQw4w9WgXcQ\"}")).Json.GetProperty("id").GetInt64();
        context.Podcasts.VideoDownloader = (_, _, _) => throw new IOException("yt-dlp no pudo leer el vídeo: HTTP Error 429");
        Assert.False(await context.Podcasts.RunNextVideoAsync(default));
        Assert.Equal("pending", context.Podcasts.Store.Episode(id).State);
        Assert.Null(context.Podcasts.Store.NextVideo(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())); // it waits before trying again

        context.Podcasts.Store.RetryVideo(id); // only a failed one is retried by hand
        context.Podcasts.Store.VideoFailed(id, 1, "x", 0, false);
        context.Podcasts.VideoDownloader = (_, _, _) => throw new InvalidOperationException("Falta yt-dlp en este equipo.");
        await context.Podcasts.RunNextVideoAsync(default);
        var episode = context.Podcasts.Store.Episode(id);
        Assert.Equal("failed", episode.State);
        Assert.Contains("yt-dlp", episode.Error);
    }

    [Fact]
    public async Task AnEpisodeIsTranscribedOnceAskedAndFailuresWaitOrSayWhy()
    {
        var context = NewContext();
        await Call(context, "/subscribe", System.Text.Json.JsonSerializer.Serialize(new { url = Serve(() => Feed(Item("1", "Uno", 1, "https://example.com/1.mp3?token=secreto"), Item("2", "Dos", 2, "https://example.com/2.mp3"))) }));
        var store = context.Podcasts.Store;
        var ids = store.OfPodcast(store.Podcasts().Single().Id, 10, 0).ToDictionary(e => e.Title, e => e.Id);
        EpisodeAudio got = null;
        context.Podcasts.EpisodeTranscriber = (audio, _) => { got = audio; return Task.FromResult("Uno.md"); };
        Assert.True((await Call(context, "/state")).Json.GetProperty("canTranscribe").GetBoolean());
        Assert.Equal(200, (await Call(context, "/transcribe", "{\"id\":" + ids["Uno"] + "}")).Status);
        Assert.Equal("pending", Assert.Single((await Call(context, "/transcripts")).Json.GetProperty("transcripts").EnumerateArray()).GetProperty("state").GetString());
        Assert.True(await context.Podcasts.RunNextTranscriptAsync(default));
        Assert.Equal(("Uno", "Mi podcast"), (got.Title, got.Show));
        Assert.Equal("done", store.Episode(ids["Uno"]).Transcript);
        Assert.False(await context.Podcasts.RunNextTranscriptAsync(default));

        // the network: waits and tries again; the address, which may be private, is not repeated
        context.Podcasts.EpisodeTranscriber = (_, _) => throw new HttpRequestException("https://example.com/2.mp3?token=secreto");
        await Call(context, "/transcribe", "{\"id\":" + ids["Dos"] + "}");
        await context.Podcasts.RunNextTranscriptAsync(default);
        var waiting = store.Episode(ids["Dos"]);
        Assert.Equal("pending", waiting.Transcript);
        Assert.DoesNotContain("secreto", waiting.TranscriptError);
        Assert.False(await context.Podcasts.RunNextTranscriptAsync(default));
        await Call(context, "/transcribe/cancel", "{\"id\":" + ids["Dos"] + "}");
        Assert.Equal("", store.Episode(ids["Dos"]).Transcript);

        context.Podcasts.EpisodeTranscriber = (_, _) => throw new InvalidOperationException("No tiene palabras que transcribir.");
        await Call(context, "/transcribe", "{\"id\":" + ids["Dos"] + "}");
        await context.Podcasts.RunNextTranscriptAsync(default);
        Assert.Equal(("failed", "No tiene palabras que transcribir."), (store.Episode(ids["Dos"]).Transcript, store.Episode(ids["Dos"]).TranscriptError));

        // cancelled under way: it stops and nothing is left of it
        context.Podcasts.EpisodeTranscriber = async (_, job) => { await Task.Delay(Timeout.Infinite, job.Cancellation); return "x.md"; };
        await Call(context, "/transcribe", "{\"id\":" + ids["Dos"] + "}");
        var running = context.Podcasts.RunNextTranscriptAsync(default);
        for (var i = 0; i < 100 && store.Episode(ids["Dos"]).Transcript != "running"; i++) await Task.Delay(50);
        await Call(context, "/transcribe/cancel", "{\"id\":" + ids["Dos"] + "}");
        Assert.True(await running.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal("", store.Episode(ids["Dos"]).Transcript);

        var request = new HttpRequest { Method = "POST", Path = "/api/v1/podcasts/transcribe", Body = "{\"id\":" + ids["Dos"] + "}" };
        Assert.Equal(403, (await new PodcastApi(context, false).HandleAsync(request)).Status);
    }

    [Fact]
    public void TheNoteOfAnEpisodeSaysWhereItComesFromAndHasParagraphs()
    {
        var episode = new EpisodeAudio("Un «título»: \"raro\"\n", "Mi podcast", "https://example.com/e", new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), "", 0, "https://example.com/a.mp3?token=secreto", null);
        var sentence = "Esta es una frase bastante normal de las que se dicen en un podcast cualquiera. ";
        var note = EpisodeNote.Build(episode, string.Concat(Enumerable.Repeat(sentence, 30)), "Whisper (x)", 5025);
        Assert.Contains("titulo: \"Un «título»: 'raro'\"\n", note);
        Assert.Contains("duracion: 1:23:45\n", note);
        Assert.Contains("fuente: Mi podcast\n", note);
        Assert.Contains("<https://example.com/e>", note);
        Assert.DoesNotContain("secreto", note);
        Assert.All(note.Split("\n\n"), p => Assert.True(p.Length < 720));
        Assert.StartsWith("2026-12-01 - Mi podcast - Un", EpisodeNote.FileStem(episode));
        Assert.Equal("es", EpisodeNote.WhisperLanguage(string.Concat(Enumerable.Repeat("Hoy hablamos de la historia de los trenes y de cómo se hicieron en el siglo pasado. ", 3))));
        Assert.Equal("auto", EpisodeNote.WhisperLanguage("Episodio 3"));
    }

    [Fact]
    public async Task WithoutPermissionToWriteNoVideoIsDownloaded()
    {
        var context = NewContext();
        var request = new HttpRequest { Method = "POST", Path = "/api/v1/podcasts/video", Body = "{\"url\":\"https://youtu.be/dQw4w9WgXcQ\"}" };
        Assert.Equal(403, (await new PodcastApi(context, false).HandleAsync(request)).Status);
    }
}
