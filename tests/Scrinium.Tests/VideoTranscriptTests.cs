using System.Net;
using System.Text;
using System.Text.Json;
using Scrinium.Audio;

using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Remote;
using Scrinium.Server;
using Scrinium.Server.Reader;
using Xunit;

namespace Scrinium.Core.Tests;

public sealed class YouTubeMediaTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?feature=x&v=dQw4w9WgXcQ&t=10", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXc", null)] // ten characters
    [InlineData("https://www.youtube.com/watch?v=--rm%20-rf%20", null)] // nothing but an id ever reaches yt-dlp
    [InlineData("https://evil.example/watch?v=dQw4w9WgXcQ", null)]
    [InlineData("file:///watch?v=dQw4w9WgXcQ", null)]
    [InlineData("", null)]
    public void OnlyTheIdOfAYouTubeVideoIsTaken(string link, string expected) => Assert.Equal(expected, YouTubeMedia.VideoId(link));

    [Fact]
    public void TheAuthorsSubtitlesInTheLanguageOfTheVideoAreChosenAndNothingElse()
    {
        var info = YouTubeMedia.ParseInfo("{\"title\":\"T\",\"language\":\"en-US\",\"duration\":61.5,\"subtitles\":{\"live_chat\":[{}],\"de\":[{}],\"en\":[{\"ext\":\"json3\"}]},\"automatic_captions\":{\"es\":[{}]}}");
        Assert.Equal(61.5, info.DurationSeconds);
        Assert.Equal("en", YouTubeMedia.ChooseSubtitles(info));
        Assert.Equal("en", YouTubeMedia.WhisperLanguage(info.Language));

        // Only YouTube's automatic captions, translated into every language: Whisper listens instead
        Assert.Null(YouTubeMedia.ChooseSubtitles(YouTubeMedia.ParseInfo("{\"language\":\"es\",\"subtitles\":{},\"automatic_captions\":{\"es\":[{}],\"en\":[{}]}}")));
        // The author's are in another language than the video's
        Assert.Null(YouTubeMedia.ChooseSubtitles(YouTubeMedia.ParseInfo("{\"language\":\"es\",\"subtitles\":{\"en\":[{}]}}")));
        Assert.Equal("es-ES", YouTubeMedia.ChooseSubtitles(YouTubeMedia.ParseInfo("{\"language\":\"es\",\"subtitles\":{\"es-ES\":[{}]}}")));
        // No language given: a single track is taken, two are not guessed between
        Assert.Equal("es", YouTubeMedia.ChooseSubtitles(YouTubeMedia.ParseInfo("{\"subtitles\":{\"es\":[{}]}}")));
        Assert.Null(YouTubeMedia.ChooseSubtitles(YouTubeMedia.ParseInfo("{\"subtitles\":{\"es\":[{}],\"en\":[{}]}}")));
        Assert.Null(YouTubeMedia.WhisperLanguage(null));
    }

    [Fact]
    public void SubtitlesBecomeParagraphsWithoutTheNoises()
    {
        const string json3 = "{\"events\":[" +
            "{\"tStartMs\":0,\"dDurationMs\":1000,\"segs\":[{\"utf8\":\"[Music]\"}]}," +
            "{\"tStartMs\":1000,\"dDurationMs\":2000,\"segs\":[{\"utf8\":\"Hello\"},{\"utf8\":\" there,\\nfriends.\"}]}," +
            "{\"tStartMs\":3000,\"dDurationMs\":1000,\"segs\":[{\"utf8\":\"Same paragraph.\"}]}," +
            "{\"tStartMs\":4000,\"segs\":[{\"utf8\":\"\\n\"}]}," +
            "{\"tStartMs\":9000,\"dDurationMs\":1000,\"segs\":[{\"utf8\":\"After a pause.\"}]}]}";
        Assert.Equal("Hello there, friends. Same paragraph.\n\nAfter a pause.", YouTubeMedia.SubtitlesToText(json3));
        Assert.Equal("", YouTubeMedia.SubtitlesToText("{}"));
    }
}

[Collection("server")]
public sealed class VideoTranscriptTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-video-" + Guid.NewGuid().ToString("N"));
    readonly List<HttpListener> _listeners = new();

    public void Dispose()
    {
        foreach (var listener in _listeners) { try { listener.Stop(); } catch (ObjectDisposedException) { } }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    // A channel's feed: what makes it a video feed is the YouTube address, so the test site serves it under the same path
    string ServeChannel()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _listeners.Add(listener);
        var xml = "<feed xmlns=\"http://www.w3.org/2005/Atom\" xmlns:media=\"http://search.yahoo.com/mrss/\"><title>Canal</title><entry><id>yt:video:dQw4w9WgXcQ</id><title>Un vídeo</title>" +
                  "<link rel=\"alternate\" href=\"https://www.youtube.com/watch?v=dQw4w9WgXcQ\"/><published>" + DateTimeOffset.UtcNow.AddDays(-1).ToString("o") + "</published>" +
                  "<media:group><media:thumbnail url=\"https://i.ytimg.com/1.jpg\"/><media:description>La descripción</media:description></media:group></entry></feed>";
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch (Exception) { return; }
                try { var bytes = Encoding.UTF8.GetBytes(xml); c.Response.ContentType = "application/atom+xml"; c.Response.OutputStream.Write(bytes); } catch (Exception) { }
                try { c.Response.Close(); } catch (Exception) { }
            }
        });
        return $"http://127.0.0.1:{port}/youtube.com/feeds/videos.xml";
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

    static async Task<(int Status, string Text)> Call(ServerContext context, HttpRequest request)
    {
        var response = await new ReaderApi(context, "").HandleAsync(request);
        return (response.Status, Encoding.UTF8.GetString(response.Body));
    }

    static HttpRequest Post(string path, string body) => new() { Method = "POST", Path = "/api/v1/reader" + path, Body = body };

    static HttpRequest Get(string path, string query)
    {
        var request = new HttpRequest { Method = "GET", Path = "/api/v1/reader" + path };
        foreach (var pair in query.Split('&')) { var parts = pair.Split('='); request.Query[parts[0]] = parts[1]; }
        return request;
    }

    [Fact]
    public async Task AVideoIsTranscribedOnRequestAndThenWorksLikeAnArticle()
    {
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "Canal", Url = ServeChannel() } });
        await context.Reader.RefreshDueAsync(default);

        var article = JsonDocument.Parse((await Call(context, Get("/article", "id=1"))).Text).RootElement;
        Assert.True(article.GetProperty("video").GetBoolean());
        Assert.Equal("dQw4w9WgXcQ", article.GetProperty("videoId").GetString());
        Assert.False(article.GetProperty("transcribed").GetBoolean());

        // Before its words come down, a summary of the description would pass for one of the video
        var refused = await Call(context, Post("/work", "{\"id\":1,\"kind\":\"summary\"}"));
        Assert.NotEqual(200, refused.Status);
        Assert.Contains("Transcribe", refused.Text);

        string asked = null;
        context.Reader.Work.VideoTranscriber = (id, job) => { asked = id; return Task.FromResult(new VideoText("Primer párrafo <b>.\n\nSegundo\npárrafo.", "Whisper (prueba)")); };
        Assert.Equal(200, (await Call(context, Post("/work", "{\"id\":1,\"kind\":\"transcribe\"}"))).Status);
        Assert.Equal(200, (await Call(context, Post("/work", "{\"id\":1,\"kind\":\"transcribe\"}"))).Status); // not a second one
        Assert.Equal(1, context.Reader.Store.ActiveWorkCount());
        Assert.True(await context.Reader.Work.RunNextMediaAsync(default));
        Assert.Equal("dQw4w9WgXcQ", asked);
        var item = context.Reader.Store.Works(5).Single();
        Assert.True(item.State == "done", item.Error);
        Assert.Contains("Whisper (prueba)", item.Result);

        article = JsonDocument.Parse((await Call(context, Get("/article", "id=1"))).Text).RootElement;
        Assert.True(article.GetProperty("transcribed").GetBoolean());
        var frame = (await Call(context, Get("/frame", "id=1"))).Text;
        Assert.Contains("Transcripción del vídeo", frame);
        Assert.Contains("Segundo párrafo.", frame);
        Assert.DoesNotContain("<b>", frame); // the words are text, never markup
        Assert.Equal(200, (await Call(context, Post("/work", "{\"id\":1,\"kind\":\"summary\"}"))).Status);
    }

    [Fact]
    public async Task WhatIsMissingFailsAtOnceAndANetworkProblemIsTriedAgain()
    {
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "Canal", Url = ServeChannel() } });
        await context.Reader.RefreshDueAsync(default);

        context.Reader.Work.VideoTranscriber = (_, _) => throw new IOException("yt-dlp no pudo leer el vídeo: HTTP Error 429");
        await Call(context, Post("/work", "{\"id\":1,\"kind\":\"transcribe\"}"));
        Assert.False(await context.Reader.Work.RunNextMediaAsync(default));
        var item = context.Reader.Store.Works(5).Single();
        Assert.Equal("pending", item.State);
        Assert.Contains("429", item.Error);

        context.Reader.Store.ForgetWork(item.Id);
        context.Reader.Work.VideoTranscriber = (_, _) => throw new InvalidOperationException("Falta yt-dlp en este equipo.");
        await Call(context, Post("/work", "{\"id\":1,\"kind\":\"transcribe\"}"));
        await context.Reader.Work.RunNextMediaAsync(default);
        item = context.Reader.Store.Works(5).Single();
        Assert.Equal("failed", item.State);
        Assert.Contains("yt-dlp", item.Error);
    }
}
