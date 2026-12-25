using System.Net;
using System.Text;
using System.Text.Json;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Remote;
using Scrinium.Server;
using Scrinium.Server.Reader;
using Xunit;

namespace Scrinium.Core.Tests;

[Collection("server")]
public sealed class ReaderTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-reader-" + Guid.NewGuid().ToString("N"));
    readonly List<HttpListener> _listeners = new();
    readonly List<System.Net.Sockets.TcpListener> _sockets = new();

    public void Dispose()
    {
        foreach (var listener in _listeners) { try { listener.Stop(); } catch (ObjectDisposedException) { } }
        foreach (var socket in _sockets) socket.Stop();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    static string Date(int daysAgo) => DateTimeOffset.UtcNow.AddDays(-daysAgo).ToString("R");

    static string Item(string guid, string title, string link, int daysAgo, string body = "<p>Texto</p>") =>
        "<item><guid>" + guid + "</guid><title>" + title + "</title><link>" + link + "</link><pubDate>" + Date(daysAgo) + "</pubDate><description>" + WebUtility.HtmlEncode(body) + "</description></item>";

    static string Rss(string title, params string[] items) => "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>" + title + "</title>" + string.Concat(items) + "</channel></rss>";

    /// <summary>A site that serves what <paramref name="respond"/> says for each request, counted, and receives conditional headers.</summary>
    string Serve(Action<HttpListenerContext> respond)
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
                // Whatever happens the request is answered: a client left waiting would hang the test
                try { respond(c); } catch (Exception ex) { c.Response.StatusCode = 500; try { Write(c, ex.Message); } catch (Exception) { } }
                try { c.Response.Close(); } catch (Exception) { }
            }
        });
        return $"http://127.0.0.1:{port}/";
    }

    static void Write(HttpListenerContext c, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        c.Response.ContentType = "application/rss+xml";
        c.Response.OutputStream.Write(bytes);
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

    static HttpRequest Get(string path, string query = "")
    {
        var request = new HttpRequest { Method = "GET", Path = "/api/v1/reader" + path };
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=');
            request.Query[parts[0]] = parts.Length > 1 ? parts[1] : "";
        }
        return request;
    }

    static HttpRequest Post(string path, string body) => new() { Method = "POST", Path = "/api/v1/reader" + path, Body = body };

    static async Task<JsonElement> Json(ServerContext context, HttpRequest request, int status = 200)
    {
        var response = await new ReaderApi(context, "").HandleAsync(request);
        var text = Encoding.UTF8.GetString(response.Body);
        Assert.True(status == response.Status, response.Status + ": " + text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public void OpmlKeepsOneLevelOfFoldersAndWritesItBack()
    {
        const string xml = "<opml version=\"1.0\"><head><title>x</title></head><body>" +
            "<outline text=\"Suelto\" xmlUrl=\"https://a.example/feed\" htmlUrl=\"https://a.example/\"/>" +
            "<outline text=\"Ciencia\"><outline title=\"Uno\" xmlUrl=\"https://b.example/feed?auth=secreto&amp;x=1\"/>" +
            "<outline text=\"Dentro\"><outline text=\"Hondo\" xmlUrl=\"https://c.example/feed\"/></outline></outline>" +
            "<outline text=\"Malo\" xmlUrl=\"ftp://d.example/feed\"/></body></opml>";
        var feeds = OpmlFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(new[] { "Suelto", "Uno", "Hondo" }, feeds.Select(f => f.Title).ToArray());
        Assert.Equal(new[] { "", "Ciencia", "Ciencia" }, feeds.Select(f => f.Folder).ToArray());
        Assert.Equal("https://b.example/feed?auth=secreto&x=1", feeds[1].Url);

        var again = OpmlFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(OpmlFile.Write(feeds, "t"))));
        Assert.Equal(feeds.Select(f => (f.Title, f.Url, f.Folder)), again.Select(f => (f.Title, f.Url, f.Folder)));

        Assert.Throws<InvalidDataException>(() => OpmlFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("<rss/>"))));
        Assert.ThrowsAny<System.Xml.XmlException>(() => OpmlFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE x [<!ENTITY a 'b'>]><opml/>"))));
    }

    [Fact]
    public void FeedReaderRepairsWhatATolerantReaderForgives()
    {
        const string xml = "\n\n<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>A &amp; B</title><item><guid>1</guid><title>Caf&eacute; &nbsp;y Tom & Jerry</title>" +
                           "<link>http://x.example/?a=1&b=2</link><description>hola\u0001</description></item></channel></rss>";
        var parsed = FeedReader.ParseDocument(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "s");
        Assert.Equal("A & B", parsed.Title);
        Assert.Single(parsed.Entries);
        Assert.Contains("Café", parsed.Entries[0].Title);
        Assert.Contains("Tom & Jerry", parsed.Entries[0].Title);
        Assert.Equal("http://x.example/?a=1&b=2", parsed.Entries[0].Link);
    }

    [Fact]
    public void AVideoFeedBringsItsPictureAndDescription()
    {
        const string xml = "<feed xmlns=\"http://www.w3.org/2005/Atom\" xmlns:media=\"http://search.yahoo.com/mrss/\"><title>Canal</title><entry><id>yt:1</id><title>Vídeo</title>" +
                           "<link rel=\"alternate\" href=\"https://www.youtube.com/watch?v=1\"/><published>2026-01-01T00:00:00Z</published>" +
                           "<media:group><media:thumbnail url=\"https://i.ytimg.com/1.jpg\"/><media:description>Línea uno &lt;b&gt;\nLínea dos</media:description></media:group></entry></feed>";
        var entry = FeedReader.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "Canal").Single();
        Assert.Contains("<img src=\"https://i.ytimg.com/1.jpg\"", entry.ContentHtml);
        Assert.Contains("<p>L&#237;nea dos</p>", entry.ContentHtml);
        Assert.Contains("&lt;b&gt;", entry.ContentHtml); // a description is text, never markup
    }

    [Fact]
    public async Task ImportReadsSavesAndOnlyTheLastDaysComeInUnread()
    {
        var site = Serve(c => Write(c, Rss("Del sitio",
            Item("nuevo", "Nuevo", "http://x.example/nuevo", 1),
            Item("viejo", "Viejo", "http://x.example/viejo", 400),
            Item("futuro", "Del futuro", "http://x.example/futuro", -30))));
        var context = NewContext();
        var imported = context.Reader.Import(new[]
        {
            new OpmlFeed { Title = "", Url = site + "feed", Folder = "Ciencia" },
            new OpmlFeed { Title = "Repetido", Url = site + "feed", Folder = "Otra" },
        });
        Assert.Equal(1, imported.Added);
        Assert.Equal(1, imported.AlreadyThere);

        await context.Reader.RefreshDueAsync(default);

        var state = await Json(context, Get("/state"));
        Assert.Equal(2, state.GetProperty("unread").GetInt32());
        var folder = state.GetProperty("folders").EnumerateArray().Single(f => f.GetProperty("feeds").GetArrayLength() > 0);
        Assert.Equal("Ciencia", folder.GetProperty("name").GetString());
        Assert.Equal("Del sitio", folder.GetProperty("feeds")[0].GetProperty("title").GetString()); // the feed's own title when the OPML gave none

        var list = await Json(context, Get("/entries", "view=unread"));
        Assert.Equal(new[] { "Nuevo", "Del futuro" }, list.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("title").GetString()).ToArray()); // oldest first; a future date does not jump the queue

        var all = await Json(context, Get("/entries", "view=all"));
        Assert.Equal(3, all.GetProperty("total").GetInt32());
        Assert.Equal("Viejo", all.GetProperty("entries")[2].GetProperty("title").GetString()); // browsing everything: newest first
    }

    [Theory]
    [InlineData("fusión nuclear", "((\"fusión\"* AND \"nuclear\"*))")]
    [InlineData("\"reactor de fusión\" -tokamak", "((\"reactor de fusión\")) NOT (\"tokamak\"*)")]
    [InlineData("gato OR perro", "((\"gato\"*) OR (\"perro\"*))")]
    [InlineData("col:x* (NEAR \"", "((\"col x\"* AND \"NEAR\"*))")]
    [InlineData("-solo", null)]
    [InlineData(" \"' * ", null)]
    public void WhatIsTypedNeverReachesTheSearchAsItsOwnSyntax(string typed, string expected) => Assert.Equal(expected, ReaderSearch.Expression(typed));

    [Fact]
    public async Task SearchingFindsTheWordsOfTheArticleTheTranscriptAndTheSummaryWithoutAccents()
    {
        var site = Serve(c => Write(c, Rss("Canal de física",
            Item("a", "Primero", "http://x.example/a", 3, "<p>La <b>fusi&#243;n</b> nuclear</p>"),
            Item("b", "Segundo", "http://x.example/b", 2, "<p class=\"tokamak\">Otra cosa</p>"),
            Item("c", "Tercero", "http://x.example/c", 1, "<p>Nada</p>"))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "Canal de física", Url = site } });
        await context.Reader.RefreshDueAsync(default);
        async Task<string[]> Find(string q) => (await Json(context, Get("/entries", "q=" + q))).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("title").GetString()).ToArray();

        Assert.Equal(new[] { "Primero" }, await Find("fusion"));
        Assert.Equal(new[] { "Primero" }, await Find("FUSIÓN nucle"));
        Assert.Empty(await Find("tokamak")); // an attribute is not text
        Assert.Equal(3, (await Find("fisica")).Length); // the name of the feed
        Assert.Equal(new[] { "Tercero", "Segundo", "Primero" }, await Find("canal")); // newest first
        Assert.Contains("\u0001fusión\u0002", (await Json(context, Get("/entries", "q=fusion"))).GetProperty("entries")[0].GetProperty("snippet").GetString());

        // What is made afterwards: the words of a video (which are its whole content), a summary; and what is taken away
        var id = (await Json(context, Get("/entries", "q=tercero"))).GetProperty("entries")[0].GetProperty("id").GetInt64();
        context.Reader.Store.SetFullContent(id, "<p>Dijo la palabra cuaternión</p>");
        Assert.Equal(new[] { "Tercero" }, await Find("cuaternion"));
        context.Reader.Store.SetSummary(id, "Un resumen sobre ornitorrincos");
        Assert.Equal(new[] { "Tercero" }, await Find("ornitorrinco"));
        Assert.Equal(new[] { "Tercero" }, await Find("cuaternion -fusion"));
        Assert.Empty(await Find("cuaternion -ornitorrinco"));
        var feed = (await Json(context, Get("/entries", "view=all"))).GetProperty("entries")[0].GetProperty("feedId").GetInt64();
        context.Reader.Store.DeleteFeed(feed);
        Assert.Empty(await Find("canal"));
    }

    [Fact]
    public async Task ADatabaseFromBeforeTheSearchIsPreparedWhole()
    {
        var site = Serve(c => Write(c, Rss("A", Item("a1", "Ornitorrinco", "http://a.example/1", 1))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "A", Url = site } });
        await context.Reader.RefreshDueAsync(default);
        var file = Path.Combine(_root, "data", "reader.db");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + file))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "DROP TRIGGER entries_search_new; DROP TRIGGER entries_search_changed; DROP TRIGGER entries_search_gone; DROP TRIGGER feeds_search_renamed; DROP TABLE search_dirty; DROP TABLE entry_text;";
            command.ExecuteNonQuery();
        }
        var store = new ReaderStore(file);
        Assert.Equal(0, store.IndexForSearch(100));
        Assert.Equal(1, store.Entries(new ReaderQuery { View = "all", Match = ReaderSearch.Expression("ornito") }).Total);
    }

    [Fact]
    public async Task TheUnreadListIgnoresFoldersAndPagesFromTheOldest()
    {
        var a = Serve(c => Write(c, Rss("A", Item("a1", "A1", "http://a.example/1", 3), Item("a2", "A2", "http://a.example/2", 1))));
        var b = Serve(c => Write(c, Rss("B", Item("b1", "B1", "http://b.example/1", 2))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "A", Url = a, Folder = "Uno" }, new OpmlFeed { Title = "B", Url = b, Folder = "Dos" } });
        await context.Reader.RefreshDueAsync(default);

        var first = await Json(context, Get("/entries", "view=unread&max=2"));
        Assert.Equal(3, first.GetProperty("total").GetInt32());
        var titles = first.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("title").GetString()).ToList();
        Assert.Equal(new[] { "A1", "B1" }, titles);
        var last = first.GetProperty("entries")[1];
        var second = await Json(context, Get("/entries", "view=unread&max=2&after=" + last.GetProperty("sortAt").GetInt64() + ":" + last.GetProperty("id").GetInt64()));
        Assert.Equal("A2", second.GetProperty("entries").EnumerateArray().Single().GetProperty("title").GetString());

        // Marks: read, favourites and a folder's own list
        var id = first.GetProperty("entries")[0].GetProperty("id").GetInt64();
        await Json(context, Post("/read", "{\"ids\":[" + id + "],\"read\":true}"));
        await Json(context, Post("/favorite", "{\"id\":" + id + ",\"on\":true}"));
        var state = await Json(context, Get("/state"));
        Assert.Equal(2, state.GetProperty("unread").GetInt32());
        Assert.Equal(1, state.GetProperty("favorites").GetInt32());
        Assert.Equal("A1", (await Json(context, Get("/entries", "view=favorites"))).GetProperty("entries")[0].GetProperty("title").GetString());
        var folder = state.GetProperty("folders").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Dos").GetProperty("id").GetInt64();
        Assert.Equal("B1", (await Json(context, Get("/entries", "view=unread&folder=" + folder))).GetProperty("entries").EnumerateArray().Single().GetProperty("title").GetString());

        var marked = await Json(context, Post("/read-all", "{\"view\":\"unread\",\"folder\":\"" + folder + "\"}"));
        Assert.Equal(1, marked.GetProperty("marked").GetInt32());
        Assert.Equal(1, (await Json(context, Get("/state"))).GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task AnArticleSeenThroughTwoFeedsComesUpOnceAndMarksSurviveARefresh()
    {
        var blog = Serve(c => Write(c, Rss("Blog", Item("b", "De un blog", "https://www.misma.example/post/?utm_source=rss", 1))));
        var planet = Serve(c => Write(c, Rss("Planeta", Item("p", "De un blog", "http://misma.example/post", 1), Item("o", "Otro", "http://otra.example/x", 2))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "Blog", Url = blog }, new OpmlFeed { Title = "Planeta", Url = planet } });
        await context.Reader.RefreshDueAsync(default);
        var list = await Json(context, Get("/entries", "view=all"));
        Assert.Equal(2, list.GetProperty("total").GetInt32());

        var id = list.GetProperty("entries").EnumerateArray().First(e => e.GetProperty("title").GetString() == "Otro").GetProperty("id").GetInt64();
        await Json(context, Post("/read", "{\"ids\":[" + id + "]}"));
        await Json(context, Post("/favorite", "{\"id\":" + id + "}"));
        await Json(context, Post("/refresh", "{}"));
        await context.Reader.RefreshDueAsync(default);

        Assert.Equal(2, (await Json(context, Get("/entries", "view=all"))).GetProperty("total").GetInt32());
        var again = await Json(context, Get("/article", "id=" + id));
        Assert.True(again.GetProperty("read").GetBoolean());
        Assert.True(again.GetProperty("favorite").GetBoolean());
    }

    [Fact]
    public async Task ItAsksPolitelyAndSaysWhatFailedWithoutRepeatingTheAddress()
    {
        var conditional = 0;
        var polite = Serve(c =>
        {
            if (c.Request.Headers["If-None-Match"] == "\"v1\"") { conditional++; c.Response.StatusCode = 304; return; }
            c.Response.Headers["ETag"] = "\"v1\"";
            Write(c, Rss("Educado", Item("1", "Uno", "http://p.example/1", 1)));
        });
        var limited = Serve(c => { c.Response.StatusCode = 429; c.Response.Headers["Retry-After"] = "7200"; });
        var missing = Serve(c => c.Response.StatusCode = 404);
        var garbage = Serve(c => Write(c, "<html><body><p>Esto no es un feed</body>"));
        var context = NewContext();
        context.Reader.Import(new[]
        {
            new OpmlFeed { Title = "Educado", Url = polite }, new OpmlFeed { Title = "Limitado", Url = limited },
            new OpmlFeed { Title = "Perdido", Url = missing + "?auth=secreto" }, new OpmlFeed { Title = "Basura", Url = garbage },
        });
        await context.Reader.RefreshDueAsync(default);

        var feeds = context.Reader.Store.Feeds().ToDictionary(f => f.Title);
        Assert.Equal("", feeds["Educado"].Error);
        Assert.Contains("esperar", feeds["Limitado"].Error);
        var wait = TimeSpan.FromMilliseconds(feeds["Limitado"].NextCheck - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Assert.InRange(wait.TotalHours, 1.5, 2.5); // what Retry-After asked, not the usual period
        Assert.Contains("404", feeds["Perdido"].Error);
        Assert.DoesNotContain("secreto", feeds["Perdido"].Error);
        Assert.NotEqual("", feeds["Basura"].Error);

        // After a failure it waits longer; the one that answered well is asked with what it said last
        Assert.True(feeds["Perdido"].NextCheck > DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds());
        context.Reader.Store.BringForward(feeds["Educado"].Id, 0);
        await context.Reader.RefreshDueAsync(default);
        Assert.Equal(1, conditional);
        Assert.Equal(1, context.Reader.Store.Feeds().Single(f => f.Title == "Educado").Unread);
    }

    async Task<(ServerContext Context, long[] Ids)> OneFeed(params string[] items)
    {
        var site = Serve(c => Write(c, Rss("S", items)));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);
        var list = (await Json(context, Get("/entries", "view=all&max=500"))).GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("id").GetInt64()).OrderBy(i => i).ToArray();
        return (context, list);
    }

    [Fact]
    public async Task AFeedThatWantsItsArticlesWholeGetsThemAloneAndLeavesAloneWhatItShould()
    {
        var (context, ids) = await OneFeed(Item("1", "Uno", "http://s.example/1", 1), Item("2", "Dos", "http://s.example/2", 2), Item("3", "Tres", "http://s.example/3", 3), Item("v", "Traducido", "http://s.example/4", 4));
        var reader = context.Reader;
        var asked = new List<string>();
        reader.FetchArticle = (link, ct) => { asked.Add(link); return Task.FromResult("<p>Entero " + link + "</p>"); };
        var feed = reader.Store.Feeds()[0].Id;

        Assert.False(await reader.RunNextAutoFullAsync(default)); // nothing until the feed asks for it

        reader.Store.SetTranslation(ids[3], "T", "<p>Traducción</p>");
        await Json(context, Post("/read", "{\"ids\":[" + ids[2] + "]}"));
        await Json(context, Post("/feed/options", "{\"id\":" + feed + ",\"alwaysFull\":true}"));
        Assert.True((await Json(context, Get("/article", "id=" + ids[0]))).GetProperty("wantFull").GetBoolean());
        while (await reader.RunNextAutoFullAsync(default)) { }

        Assert.Equal(2, asked.Count); // not the read one, nor the translated one, whose translation a download would take away
        Assert.Contains("Entero", reader.Store.Entry(ids[0]).FullContent);
        Assert.Null(reader.Store.Entry(ids[2]).FullContent);
        Assert.Null(reader.Store.Entry(ids[3]).FullContent);
        Assert.NotNull(reader.Store.Entry(ids[3]).Translation);

        // Opening the read one brings it; going back to what the feed brings stays that way
        Assert.True((await Json(context, Post("/full-auto", "{\"id\":" + ids[2] + "}"))).GetProperty("full").GetBoolean());
        await Json(context, Post("/full", "{\"id\":" + ids[0] + ",\"full\":false}"));
        Assert.False((await Json(context, Get("/article", "id=" + ids[0]))).GetProperty("wantFull").GetBoolean());
        Assert.False(await reader.RunNextAutoFullAsync(default));
    }

    [Fact]
    public async Task APageThatFailsToDownloadIsTriedALimitedNumberOfTimes()
    {
        var (context, ids) = await OneFeed(Item("1", "Uno", "http://s.example/1", 1));
        var reader = context.Reader;
        var tries = 0;
        reader.FetchArticle = (link, ct) => { tries++; throw new HttpRequestException("http://secreto.example/token"); };
        reader.Store.SetFeedOptions(reader.Store.Feeds()[0].Id, true, null);

        Assert.True(await reader.RunNextAutoFullAsync(default));
        Assert.Equal(1, tries);
        Assert.False(await reader.RunNextAutoFullAsync(default)); // it waits before trying again

        Assert.False((await Json(context, Post("/full-auto", "{\"id\":" + ids[0] + "}"))).GetProperty("full").GetBoolean());
        Assert.False((await Json(context, Post("/full-auto", "{\"id\":" + ids[0] + "}"))).GetProperty("full").GetBoolean());
        Assert.Equal(ReaderStore.MaxFullTries, tries);
        Assert.False((await Json(context, Post("/full-auto", "{\"id\":" + ids[0] + "}"))).GetProperty("full").GetBoolean());
        Assert.Equal(ReaderStore.MaxFullTries, tries);
        Assert.Null(reader.Store.NextAutoFull(long.MaxValue));
    }

    [Fact]
    public async Task AFeedHasItsStyleAndAnArticleCanStillHaveItsOwn()
    {
        var (context, ids) = await OneFeed(Item("1", "Uno", "http://s.example/1", 1), Item("2", "Dos", "http://s.example/2", 2));
        var cssFolder = Path.Combine(context.DataDir, "css");
        Directory.CreateDirectory(cssFolder);
        File.WriteAllText(Path.Combine(cssFolder, "feed.css"), "body{color:rebeccapurple}");
        File.WriteAllText(Path.Combine(cssFolder, "propio.css"), "body{color:tomato}");
        var feed = context.Reader.Store.Feeds()[0].Id;
        var api = new ReaderApi(context, "");
        async Task<string> Frame(long id) => Encoding.UTF8.GetString((await api.HandleAsync(Get("/frame", "id=" + id))).Body);

        await Json(context, Post("/feed/options", "{\"id\":" + feed + ",\"css\":\"../secreto.css\"}"), 400);
        await Json(context, Post("/feed/options", "{\"id\":" + feed + ",\"css\":\"feed.css\"}"));
        await Json(context, Post("/css", "{\"id\":" + ids[1] + ",\"css\":\"propio.css\"}"));

        Assert.Contains("rebeccapurple", await Frame(ids[0]));
        Assert.Contains("tomato", await Frame(ids[1]));
        Assert.DoesNotContain("rebeccapurple", await Frame(ids[1]));
        Assert.Equal("feed.css", (await Json(context, Get("/article", "id=" + ids[0]))).GetProperty("feedCss").GetString());
        Assert.Equal("feed.css", context.Reader.Store.Entry(ids[0]).EffectiveCss);
        Assert.Equal("feed.css", (await Json(context, Get("/state"))).GetProperty("loose")[0].GetProperty("css").GetString());

        await Json(context, Post("/feed/options", "{\"id\":" + feed + ",\"css\":\"\"}"));
        Assert.DoesNotContain("rebeccapurple", await Frame(ids[0]));
    }

    [Fact]
    public async Task TheCleanUpTakesOnlyOldReadArticlesAndTheyDoNotComeBack()
    {
        var (context, ids) = await OneFeed(
            Item("reciente", "Reciente", "http://s.example/a", 1), Item("viejo", "Viejo", "http://s.example/b", 400), Item("favorito", "Favorito", "http://s.example/c", 400),
            Item("pendiente", "Con trabajo", "http://s.example/d", 400), Item("sinleer", "Sin leer", "http://s.example/e", 400));
        var reader = context.Reader;
        var byTitle = ids.ToDictionary(i => reader.Store.Entry(i).Title);
        await Json(context, Post("/read", "{\"ids\":[" + string.Join(",", ids) + "]}"));
        await Json(context, Post("/read", "{\"ids\":[" + byTitle["Sin leer"] + "],\"read\":false}"));
        await Json(context, Post("/favorite", "{\"id\":" + byTitle["Favorito"] + "}"));
        reader.Store.AddWork(byTitle["Con trabajo"], "summary", "", false, 0);

        await Json(context, Post("/cleanup", "{\"months\":0}"), 400);
        await Json(context, Post("/cleanup", "{\"months\":999}"), 400);
        Assert.Equal(1, (await Json(context, Post("/cleanup", "{\"months\":6,\"preview\":true}"))).GetProperty("count").GetInt32());
        Assert.NotNull(reader.Store.Entry(byTitle["Viejo"])); // a preview deletes nothing
        Assert.Equal(1, (await Json(context, Post("/cleanup", "{\"months\":6}"))).GetProperty("count").GetInt32());

        Assert.Null(reader.Store.Entry(byTitle["Viejo"]));
        foreach (var kept in new[] { "Reciente", "Favorito", "Con trabajo", "Sin leer" }) Assert.NotNull(reader.Store.Entry(byTitle[kept]));

        // The feed still lists it: it must not come back as new
        await Json(context, Post("/refresh", "{}"));
        await context.Reader.RefreshDueAsync(default);
        Assert.Equal(4, (await Json(context, Get("/entries", "view=all"))).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task WithAPeriodSetTheCleanUpRunsOnItsOwnOnceADay()
    {
        var (context, ids) = await OneFeed(Item("1", "Viejo", "http://s.example/1", 400), Item("2", "Otro viejo", "http://s.example/2", 400));
        var reader = context.Reader;
        await Json(context, Post("/read", "{\"ids\":[" + ids[1] + "],\"read\":false}")); // what is this old comes in already read

        Assert.Equal(0, reader.CleanUpIfDue()); // nothing without a period
        await Json(context, Post("/settings", "{\"keepMonths\":500}"), 400);
        await Json(context, Post("/settings", "{\"keepMonths\":6}"));
        Assert.Equal(6, (await Json(context, Get("/state"))).GetProperty("keepMonths").GetInt32());
        Assert.Equal(1, reader.CleanUpIfDue());
        Assert.Null(reader.Store.Entry(ids[0]));

        await Json(context, Post("/read", "{\"ids\":[" + ids[1] + "]}"));
        Assert.Equal(0, reader.CleanUpIfDue()); // not again today
        Assert.NotNull(reader.Store.Entry(ids[1]));
    }

    [Fact]
    public async Task TheFrameIsCleanAndHonoursTheChosenStyle()
    {
        var site = Serve(c => Write(c, Rss("S", Item("1", "Uno", "http://s.example/1", 1, "<p>Texto</p><script>alert(1)</script>"))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);
        var cssFolder = Path.Combine(context.DataDir, "css");
        Directory.CreateDirectory(cssFolder);
        File.WriteAllText(Path.Combine(cssFolder, "mio.css"), "body{color:rebeccapurple}");
        var id = (await Json(context, Get("/entries", "view=unread"))).GetProperty("entries")[0].GetProperty("id").GetInt64();

        var api = new ReaderApi(context, "");
        var plain = await api.HandleAsync(Get("/frame", "id=" + id));
        var html = Encoding.UTF8.GetString(plain.Body);
        Assert.DoesNotContain("<script", html);
        Assert.Contains("default-src 'none'", plain.Headers["Content-Security-Policy"]);
        Assert.DoesNotContain("rebeccapurple", html);

        Assert.Contains("mio.css", (await Json(context, Get("/state"))).GetProperty("css").EnumerateArray().Select(e => e.GetString()));
        await Json(context, Post("/css", "{\"id\":" + id + ",\"css\":\"../secreto.css\"}"), 400);
        await Json(context, Post("/css", "{\"id\":" + id + ",\"css\":\"mio.css\"}"));
        Assert.Contains("rebeccapurple", Encoding.UTF8.GetString((await api.HandleAsync(Get("/frame", "id=" + id))).Body));
        Assert.Equal("mio.css", (await Json(context, Get("/article", "id=" + id))).GetProperty("css").GetString());
        Assert.Equal(404, (await api.HandleAsync(Get("/frame", "id=999"))).Status);
    }

    [Fact]
    public async Task SubscriptionsCanBeManagedAndExported()
    {
        var site = Serve(c => Write(c, Rss("S", Item("1", "Uno", "http://s.example/1", 1))));
        var context = NewContext();
        var added = await Json(context, Post("/feed/add", "{\"url\":\"" + site + "\",\"folder\":\"Mía\"}"));
        var id = added.GetProperty("id").GetInt64();
        await Json(context, Post("/feed/add", "{\"url\":\"" + site + "\"}"), 400);
        await Json(context, Post("/feed/add", "{\"url\":\"file:///etc/passwd\"}"), 400);
        await context.Reader.RefreshDueAsync(default);

        await Json(context, Post("/feed/edit", "{\"id\":" + id + ",\"title\":\"Nuevo nombre\",\"folder\":\"Otra\"}"));
        var opml = Encoding.UTF8.GetString((await new ReaderApi(context, "").HandleAsync(Get("/export"))).Body);
        var feeds = OpmlFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(opml)));
        Assert.Equal(("Nuevo nombre", "Otra"), (feeds.Single().Title, feeds.Single().Folder));

        var state = await Json(context, Get("/state"));
        var other = state.GetProperty("folders").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Otra").GetProperty("id").GetInt64();
        await Json(context, Post("/folder/rename", "{\"id\":" + other + ",\"name\":\"Mía\"}"), 400); // already taken
        await Json(context, Post("/folder/delete", "{\"id\":" + other + "}"));
        Assert.Equal(1, (await Json(context, Get("/state"))).GetProperty("loose").GetArrayLength()); // the feed stays, without a folder

        await Json(context, Post("/settings", "{\"hours\":0}"), 400);
        await Json(context, Post("/settings", "{\"hours\":6}"));
        Assert.Equal(6, (await Json(context, Get("/state"))).GetProperty("hours").GetInt32());

        await Json(context, Post("/feed/delete", "{\"id\":" + id + "}"));
        var after = await Json(context, Get("/state"));
        Assert.Equal(0, after.GetProperty("feedCount").GetInt32());
        Assert.Equal(0, after.GetProperty("unread").GetInt32()); // with its articles

        var bad = await Json(context, Post("/import", "esto no es xml"), 400);
        Assert.Contains("OPML", bad.GetProperty("error").GetString());
    }

    string StartModel(Func<string, string> answer, Func<bool> asleep = null)
    {
        if (asleep != null) return StartSleepyModel(answer, asleep);
        return Serve(c =>
        {
            if (c.Request.Url.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)) { Write(c, "{\"data\":[{\"id\":\"modelo-falso\"}]}"); return; }
            using var reader = new StreamReader(c.Request.InputStream);
            Write(c, JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = answer(reader.ReadToEnd()) } } } }));
        });
    }

    /// <summary>
    /// A model that can be asleep: then it drops the connection without answering, like a computer that is off. HttpListener cannot do that on
    /// Linux (its Abort still answers 200), so this one speaks just enough HTTP over a socket.
    /// </summary>
    string StartSleepyModel(Func<string, string> answer, Func<bool> asleep)
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _sockets.Add(listener);
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            var stream = client.GetStream();
                            var (path, body) = await ReadRequestAsync(stream);
                            if (asleep()) { client.Client.LingerState = new System.Net.Sockets.LingerOption(true, 0); return; } // closes with a reset
                            var reply = path.EndsWith("/models", StringComparison.Ordinal)
                                ? "{\"data\":[{\"id\":\"modelo-falso\"}]}"
                                : JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = answer(body) } } } });
                            var bytes = Encoding.UTF8.GetBytes(reply);
                            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(head);
                            await stream.WriteAsync(bytes);
                        }
                        catch (IOException) { }
                    }
                });
            }
        });
        return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
    }

    /// <summary>The path and body of one HTTP request (the body by its Content-Length).</summary>
    static async Task<(string Path, string Body)> ReadRequestAsync(Stream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (!(buffer.Count >= 4 && buffer[^4] == 13 && buffer[^3] == 10 && buffer[^2] == 13 && buffer[^1] == 10))
        {
            if (await stream.ReadAsync(one) == 0) throw new IOException("Petición cortada");
            buffer.Add(one[0]);
        }
        var lines = Encoding.ASCII.GetString(buffer.ToArray()).Split("\r\n");
        var length = lines.Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Select(l => int.Parse(l.Substring(15).Trim())).FirstOrDefault();
        var body = new byte[length];
        for (var read = 0; read < length;)
        {
            var n = await stream.ReadAsync(body.AsMemory(read));
            if (n == 0) throw new IOException("Petición cortada");
            read += n;
        }
        return (lines[0].Split(' ')[1], Encoding.UTF8.GetString(body));
    }

    ServerContext ContextWithModel(string model)
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            Web = new { Enabled = true, AllowInbox = true },
            Ai = new { Provider = "LmStudio", LmStudioNativeApi = false, LmStudioUrl = model, LmStudioModel = "modelo-falso", Language = "español" },
        }));
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        return new ServerContext(data);
    }

    static readonly string LongBody = "<p>" + string.Concat(Enumerable.Repeat("Este artículo habla de la fianza de un alquiler y de cuándo se devuelve al inquilino. ", 8)) + "</p>";

    [Fact]
    public async Task ASummaryWaitsForTheModelThenGoesToTheInboxAndStays()
    {
        var site = Serve(c => Write(c, Rss("S", Item("1", "Sobre la fianza", "http://s.example/1", 1, LongBody))));
        var sleeping = true;
        var model = StartModel(_ => "# Resumen\n\nLa fianza se devuelve.", () => sleeping);
        var context = ContextWithModel(model);
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);

        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"summary\"}"));
        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"summary\"}")); // not a second one
        Assert.Equal(1, context.Reader.Store.ActiveWorkCount());

        // The laptop is asleep: nothing is lost and it is not an error
        Assert.False(await context.Reader.Work.RunNextAiAsync(default));
        Assert.True(context.Reader.Work.AiWaiting);
        Assert.Equal("pending", context.Reader.Store.Works(5).Single().State);
        Assert.Equal(0, context.Reader.Store.Works(5).Single().Attempts);

        // A restart in the middle of it loses nothing either
        var again = new ServerContext(context.DataDir);
        Assert.Equal(1, again.Reader.Store.ActiveWorkCount());

        sleeping = false;
        Assert.True(await again.Reader.Work.RunNextAiAsync(default));
        Assert.False(again.Reader.Work.AiWaiting);
        var item = again.Reader.Store.Works(5).Single();
        Assert.True(item.State == "done", item.Error);

        var saved = Directory.GetFiles(again.InboxPath, "*.md").Single();
        Assert.Contains("Sobre la fianza - resumen", Path.GetFileName(saved));
        Assert.Contains("La fianza se devuelve", File.ReadAllText(saved));
        Assert.True((await Json(again, Get("/article", "id=1"))).GetProperty("hasSummary").GetBoolean());
        Assert.Contains("La fianza se devuelve", Encoding.UTF8.GetString((await new ReaderApi(again, "").HandleAsync(Get("/frame", "id=1&summary=1"))).Body));
    }

    [Fact]
    public async Task ATaskWithItsOwnLocalModelWaitsForItWhateverTheDefaultProviderIs()
    {
        var site = Serve(c => Write(c, Rss("S", Item("1", "Sobre la fianza", "http://s.example/1", 1, LongBody))));
        var sleeping = true;
        var model = StartModel(_ => "# Resumen\n\nHecho.", () => sleeping);
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            Web = new { Enabled = true, AllowInbox = true },
            Ai = new { Provider = "Gemini", LmStudioNativeApi = false, LmStudioUrl = model, LmStudioModel = "modelo-falso", Language = "español", TaskModels = new Dictionary<string, string> { ["summary"] = "LmStudio|modelo-falso" } },
        }));
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        var context = new ServerContext(data);
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);

        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"summary\"}"));
        Assert.False(await context.Reader.Work.RunNextAiAsync(default));
        Assert.True(context.Reader.Work.AiWaiting);
        Assert.Equal(0, context.Reader.Store.Works(5).Single().Attempts);

        sleeping = false;
        await context.Reader.Work.RunNextAiAsync(default);
        var item = context.Reader.Store.Works(5).Single();
        Assert.True(item.State == "done", item.Error);
    }

    [Fact]
    public async Task ATranslationIsKeptAndCanBeSwitchedOff()
    {
        var site = Serve(c => Write(c, Rss("S", Item("1", "About the deposit", "http://s.example/1", 1, "<p>The deposit is returned at the end of the contract and this text is clearly written in English.</p>"))));
        var model = StartModel(request =>
        {
            // Whatever the fragments are, they come back marked, in the same number: that is the contract
            using var document = JsonDocument.Parse(request);
            var user = document.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
            var fragments = FeedTranslationPrompt.ParseNumbered(user);
            if (fragments.Count == 0) return "inglés"; // it asked what language this is
            return string.Join("\n", fragments.Select(f => "[" + (f.Key + 1) + "] ES: " + f.Value));
        });
        var context = ContextWithModel(model);
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);

        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"translate\"}"));
        await context.Reader.Work.RunNextAiAsync(default);
        var item = context.Reader.Store.Works(5).Single();
        Assert.True(item.State == "done", item.Error);

        var api = new ReaderApi(context, "");
        var article = await Json(context, Get("/article", "id=1"));
        Assert.True(article.GetProperty("showTranslated").GetBoolean());
        var frame = Encoding.UTF8.GetString((await api.HandleAsync(Get("/frame", "id=1"))).Body);
        Assert.Contains("ES: The deposit", frame);
        Assert.Contains("ES: About the deposit", frame); // the title too

        await Json(context, Post("/view", "{\"id\":1,\"translated\":false}"));
        Assert.DoesNotContain("ES: The deposit", Encoding.UTF8.GetString((await api.HandleAsync(Get("/frame", "id=1"))).Body));
        await Json(context, Post("/view", "{\"id\":1,\"translated\":true}"));
        Assert.Contains("ES: The deposit", Encoding.UTF8.GetString((await api.HandleAsync(Get("/frame", "id=1"))).Body));
    }

    [Fact]
    public async Task APdfWaitsForItsTranslationAndCarriesWhatWasOnScreen()
    {
        var site = Serve(c => Write(c, Rss("S", Item("1", "Uno", "http://s.example/1", 1, "<p>Texto</p>"))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);
        var store = context.Reader.Store;

        store.AddWork(1, ReaderWork.Translate, "", false, 1);
        await Json(context, Post("/css", "{\"id\":1,\"css\":\"\"}"));
        if (context.Reader.Work.BrowserPath() == null) return; // no browser on this machine: the rest needs one
        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"pdf\"}"));
        Assert.True(store.Works(5).Single(w => w.Kind == ReaderWork.Pdf).Translated);
        Assert.Null(store.NextPdf()); // its translation is still on its way

        var translation = store.Works(5).Single(w => w.Kind == ReaderWork.Translate);
        store.FinishWork(translation.Id, "");
        store.SetTranslation(1, "Uno en español", "<p>Texto traducido</p>");
        Assert.NotNull(store.NextPdf());

        await Json(context, Post("/view", "{\"id\":1,\"translated\":false}")); // what counts is what was asked for
        await using var renderer = new ReaderPdf(context.DataDir, context.Reader.Work.BrowserPath());
        await context.Reader.Work.RunNextPdfAsync(renderer, default);
        var item = store.Works(5).Single(w => w.Kind == ReaderWork.Pdf);
        Assert.True(item.State == "done", item.Error);
        Assert.EndsWith("_ES.pdf", item.Result);
        Assert.Contains("Uno en español", item.Result);
        var path = Path.Combine(context.InboxPath, item.Result);
        Assert.True(new FileInfo(path).Length > 1000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(path).Take(4).ToArray()));
        Assert.True((await Json(context, Get("/article", "id=1"))).GetProperty("read").GetBoolean());
        Assert.Empty(Directory.GetFiles(context.InboxPath, "~*"));
    }

    [Fact]
    public async Task APdfNeverTouchesTheLocalNetwork()
    {
        var page = "file:///x/render.html";
        Assert.True(await ReaderPdf.AllowedAsync(page, page));
        Assert.True(await ReaderPdf.AllowedAsync("data:image/png;base64,AAAA", page));
        Assert.False(await ReaderPdf.AllowedAsync("file:///c:/secreto.txt", page));
        Assert.False(await ReaderPdf.AllowedAsync("http://127.0.0.1:8787/api/session", page));
        Assert.False(await ReaderPdf.AllowedAsync("http://192.168.1.1/admin.png", page));
        Assert.False(await ReaderPdf.AllowedAsync("http://localhost/x.png", page));
        Assert.False(await ReaderPdf.AllowedAsync("ftp://8.8.8.8/x.png", page));

        var hits = 0;
        var local = Serve(c => { hits++; c.Response.StatusCode = 404; });
        var site = Serve(c => Write(c, Rss("S", Item("1", "Con imagen", "http://s.example/1", 1, "<p>Texto</p><img src=\"" + local + "espia.png\">"))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);
        if (context.Reader.Work.BrowserPath() == null) return;
        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"pdf\"}"));
        await using var renderer = new ReaderPdf(context.DataDir, context.Reader.Work.BrowserPath());
        await context.Reader.Work.RunNextPdfAsync(renderer, default);
        var item = context.Reader.Store.Works(5).Single();
        Assert.True(item.State == "done", item.Error);
        Assert.Equal(0, hits);
    }

    [Fact]
    public async Task TheServiceGetsItsPdfFromTheWorkerThroughTheFolder()
    {
        var context = NewContext();
        var browser = context.Reader.Work.BrowserPath();
        if (browser == null) return;
        Task worker = null;
        await using var renderer = new TaskPdfRenderer(context.DataDir, () => worker ??= ReaderPdfWorker.RunAsync(context.DataDir, browser, default, TimeSpan.FromSeconds(2)));
        var target = Path.Combine(context.InboxPath, "articulo.pdf");
        Directory.CreateDirectory(context.InboxPath);

        await renderer.RenderAsync("<html><body><p>Hola</p></body></html>", target, new PdfProfile(), "cabecera", default);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(target).Take(4).ToArray()));
        Assert.Empty(Directory.GetFiles(ReaderPdfSpool.Folder(context.DataDir)));
        Assert.Empty(Directory.GetFiles(context.InboxPath, "~*"));
        await worker;
    }

    [Fact]
    public async Task TheWorkerSaysWhyAndTheServiceWaitsNoLongerThanItShould()
    {
        var context = NewContext();
        Directory.CreateDirectory(context.InboxPath);
        var target = Path.Combine(context.InboxPath, "articulo.pdf");

        // No browser on the worker's side: the reason comes back as the error
        Task worker = null;
        await using (var renderer = new TaskPdfRenderer(context.DataDir, () => worker ??= ReaderPdfWorker.RunAsync(context.DataDir, null, default, TimeSpan.FromSeconds(1))))
        {
            var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => renderer.RenderAsync("<p>x</p>", target, new PdfProfile(), "", default));
            Assert.Contains("Edge", failed.Message);
        }
        await worker;

        // No worker at all: it does not wait for ever, and leaves nothing behind
        await using (var renderer = new TaskPdfRenderer(context.DataDir, () => { }, TimeSpan.FromMilliseconds(400)))
            await Assert.ThrowsAsync<InvalidOperationException>(() => renderer.RenderAsync("<p>x</p>", target, new PdfProfile(), "", default));
        Assert.Empty(Directory.GetFiles(ReaderPdfSpool.Folder(context.DataDir)));

        // The task is missing: what to do is said
        await using (var renderer = new TaskPdfRenderer(context.DataDir, () => throw new InvalidOperationException("Falta la tarea")))
            Assert.Contains("Falta la tarea", (await Assert.ThrowsAsync<InvalidOperationException>(() => renderer.RenderAsync("<p>x</p>", target, new PdfProfile(), "", default))).Message);
        Assert.False(File.Exists(target));

        // A file that is not a request is left alone
        var odd = Path.Combine(ReaderPdfSpool.Folder(context.DataDir), "..evil.json");
        File.WriteAllText(odd, "{}");
        await ReaderPdfWorker.RunAsync(context.DataDir, null, default, TimeSpan.FromMilliseconds(300));
        Assert.True(File.Exists(odd));
    }

    [Fact]
    public void TheTaskRunsAsAPersonWithoutAPasswordAndEachDataFolderHasItsOwn()
    {
        var xml = System.Xml.Linq.XDocument.Parse(ReaderPdfSpool.TaskXml("EQUIPO\\ana", @"C:\Program Files\Scrinium\server\scrinium-server.exe", @"C:\ProgramData\Scrinium Server"));
        string Value(string name) => xml.Descendants().Single(e => e.Name.LocalName == name).Value;
        Assert.Equal("S4U", Value("LogonType"));
        Assert.Equal("LeastPrivilege", Value("RunLevel"));
        Assert.Equal("EQUIPO\\ana", Value("UserId"));
        Assert.Equal("--data \"C:\\ProgramData\\Scrinium Server\" pdf-worker", Value("Arguments"));
        Assert.Equal("IgnoreNew", Value("MultipleInstancesPolicy"));
        Assert.NotEqual(ReaderPdfSpool.TaskName(@"C:\a"), ReaderPdfSpool.TaskName(@"C:\b"));
        Assert.Equal(ReaderPdfSpool.TaskName(@"C:\A\"), ReaderPdfSpool.TaskName(@"c:\a"));
    }

    [Fact]
    public async Task WorkIsRefusedWhenTheServerDoesNotAllowItAndCanBeRetriedOrForgotten()
    {
        var site = Serve(c => Write(c, Rss("S", Item("1", "Uno", "http://s.example/1", 1), Item("2", "Dos", "https://www.youtube.com/watch?v=1", 1))));
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await context.Reader.RefreshDueAsync(default);
        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"otra cosa\"}"), 400);
        await Json(context, Post("/work", "{\"id\":99,\"kind\":\"summary\"}"), 400);

        await Json(context, Post("/work", "{\"id\":1,\"kind\":\"summary\"}"));
        var item = context.Reader.Store.Works(5).Single();
        context.Reader.Store.FailWork(item.Id, 3, "Se rompió");
        var listed = (await Json(context, Get("/work"))).GetProperty("items")[0];
        Assert.Equal("failed", listed.GetProperty("state").GetString());
        Assert.Equal("Se rompió", listed.GetProperty("error").GetString());
        await Json(context, Post("/work/retry", "{\"id\":" + item.Id + "}"));
        Assert.Equal(1, context.Reader.Store.ActiveWorkCount());
        await Json(context, Post("/work/forget", "{\"id\":" + item.Id + "}"));
        Assert.Empty(context.Reader.Store.Works(5));

        var data = context.DataDir;
        File.WriteAllText(Path.Combine(data, "machine.json"), "{\"Web\":{\"Enabled\":true,\"AllowInbox\":false}}");
        var closed = new ServerContext(data);
        await Json(closed, Post("/work", "{\"id\":1,\"kind\":\"summary\"}"), 403);
        Assert.False((await Json(closed, Get("/state"))).GetProperty("canWork").GetBoolean());
    }

    [Fact]
    public async Task QuitarTodosLeavesOnlyWhatIsRunning()
    {
        var (context, ids) = await OneFeed(Item("1", "Uno", "http://s.example/1", 1), Item("2", "Dos", "http://s.example/2", 2), Item("3", "Tres", "http://s.example/3", 3));
        var store = context.Reader.Store;
        foreach (var id in ids) await Json(context, Post("/work", "{\"id\":" + id + ",\"kind\":\"summary\"}"));
        var running = store.NextWork(ReaderWork.Summary);
        store.StartWork(running.Id);
        var works = store.Works(5);
        store.FailWork(works.First(w => w.Id != running.Id).Id, 3, "Se rompió");

        Assert.Equal(2, (await Json(context, Post("/work/forget-all", "{}"))).GetProperty("count").GetInt32());

        Assert.Equal(running.Id, store.Works(5).Single().Id);
    }

    [Fact]
    public async Task AnArticleOnTheLocalNetworkIsNotDownloaded()
    {
        var pages = 0;
        var site = Serve(c => { pages++; Write(c, "<html><body><p>De la red local</p></body></html>"); });
        var (context, ids) = await OneFeed(Item("1", "Uno", site + "uno", 1));

        await Assert.ThrowsAnyAsync<Exception>(() => context.Reader.FullArticleAsync(ids[0], true, default));

        Assert.Equal(0, pages);
        Assert.Null(context.Reader.Store.Entry(ids[0]).FullContent);
    }

    [Fact]
    public async Task ASuspendedFeedIsLeftAloneUntilItComesBack()
    {
        var hits = 0;
        var broken = false;
        var site = Serve(c =>
        {
            hits++;
            if (broken) { c.Response.StatusCode = 500; return; }
            Write(c, Rss("S", Item("1", "Uno", "http://s.example/1", 1)));
        });
        var context = NewContext();
        var reader = context.Reader;
        reader.FetchArticle = (link, ct) => Task.FromResult("<p>Entero</p>");
        reader.Import(new[] { new OpmlFeed { Title = "S", Url = site } });
        await reader.RefreshDueAsync(default);
        Assert.Equal(1, hits);
        var feed = reader.Store.Feeds()[0].Id;

        broken = true;
        reader.Store.BringForward(feed, 0);
        await reader.RefreshDueAsync(default);
        Assert.Equal(1, (await Json(context, Get("/state"))).GetProperty("failing").GetInt32());

        await Json(context, Post("/feed/options", "{\"id\":" + feed + ",\"paused\":true,\"alwaysFull\":true}"));
        var state = await Json(context, Get("/state"));
        Assert.True(state.GetProperty("loose")[0].GetProperty("paused").GetBoolean());
        Assert.Equal(0, state.GetProperty("failing").GetInt32()); // suspending one that fails is a way to stop hearing about it

        // Nothing reaches its site, not even «Actualizar ahora», and what it brought stays
        var before = hits;
        reader.Store.BringForward(null, 0);
        await reader.RefreshDueAsync(default);
        Assert.Equal(before, hits);
        Assert.False(await reader.RunNextAutoFullAsync(default));
        Assert.Single((await Json(context, Get("/entries", "view=all&max=10"))).GetProperty("entries").EnumerateArray());

        // Other options leave it as it is
        await Json(context, Post("/feed/options", "{\"id\":" + feed + ",\"css\":\"\"}"));
        Assert.True(reader.Store.Feed(feed).Paused);

        broken = false;
        reader.Store.BringForward(feed, long.MaxValue / 2);
        await Json(context, Post("/feed/options", "{\"id\":" + feed + ",\"paused\":false}"));
        await reader.RefreshDueAsync(default); // read at once, though its turn was far away
        Assert.Equal(before + 1, hits);
        Assert.Equal("", reader.Store.Feed(feed).Error);
        Assert.True(await reader.RunNextAutoFullAsync(default));
    }
}
