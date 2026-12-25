using System.Net;
using System.Text;
using Scrinium.Core.Platform;
using Scrinium.Feeds;
using Scrinium.Server;
using Scrinium.Server.Semantic;
using Xunit;

namespace Scrinium.Core.Tests;

[Collection("server")]
public sealed class SemanticTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-semantic-" + Guid.NewGuid().ToString("N"));
    readonly List<HttpListener> _listeners = new();

    public void Dispose()
    {
        foreach (var listener in _listeners) { try { listener.Stop(); } catch (ObjectDisposedException) { } }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>A stand-in for the model: words hashed into the 384 dimensions, so texts that share words are close. Enough to test what is kept and found.</summary>
    static float[] Words(string text)
    {
        var vector = new float[E5Embedder.Dimensions];
        foreach (var word in AskService.Fold(text).Split(new[] { ' ', '.', ',', '\n', ':', '?', '¿', '—' }, StringSplitOptions.RemoveEmptyEntries))
            if (word.Length > 3) vector[(int)((uint)word.GetHashCode() % E5Embedder.Dimensions)] += 1;
        var norm = (float)Math.Sqrt(vector.Sum(v => v * v));
        if (norm > 0) for (var i = 0; i < vector.Length; i++) vector[i] /= norm;
        return vector;
    }

    [Fact]
    public void APassageFoundBothWaysComesFirst()
    {
        var fused = AskService.Fuse(
            new List<(string, int, string)> { ("a", 0, "A0"), ("b", 3, "B3"), ("c", 1, "C1") },
            new List<(string, int, string)> { ("d", 2, "D2"), ("b", 3, "B3"), ("a", 5, "A5") });
        Assert.Equal(("b", 3), (fused[0].Document, fused[0].Position));
        Assert.Equal(5, fused.Count); // «b 3» once
    }

    [Fact]
    public void AVectorKeptInEightBitsStillPointsTheSameWay()
    {
        var random = new Random(7);
        var vector = Enumerable.Range(0, E5Embedder.Dimensions).Select(_ => (float)(random.NextDouble() - 0.5)).ToArray();
        var norm = (float)Math.Sqrt(vector.Sum(v => v * v));
        vector = vector.Select(v => v / norm).ToArray();
        var (bytes, scale) = SemanticStore.Quantize(vector);
        double dot = 0;
        for (var i = 0; i < vector.Length; i++) dot += vector[i] * (sbyte)bytes[i] * scale;
        Assert.InRange(dot, 0.999, 1.001);
    }

    /// <summary>What is saved, changed and deleted after the first search has to be found (or not) as if everything had been read again, also when it takes several blocks.</summary>
    [Fact]
    public void WhatChangesAfterLoadingIsFoundAsIfReadAgain()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "semantic.db");
        var store = new SemanticStore(path);
        var random = new Random(3);
        float[] Vector() => Enumerable.Range(0, E5Embedder.Dimensions).Select(_ => (float)(random.NextDouble() - 0.5)).ToArray();
        void Save(string key, int passages) => store.Save(new SemanticSource { Key = key, IndexName = "B", FullPath = key, Signature = "1" },
            Enumerable.Range(0, passages).Select(i => key + " " + i).ToList(), Enumerable.Range(0, passages).Select(_ => Vector()).ToList());
        for (var d = 0; d < 5; d++) Save("d" + d, 8000);
        var query = Vector();
        Assert.Equal(10, store.Search(query, 10).Count); // now it is in memory
        Save("d1", 7000);
        Save("new", 40000);
        Save("empty", 0);
        store.Delete(new[] { "d3" });
        Assert.Equal((5, 71000), store.Counts());

        var again = new SemanticStore(path);
        string Of(IEnumerable<SemanticHit> hits) => string.Join("|", hits.Select(h => h.Source.Key + ":" + h.Position + ":" + h.Text + ":" + h.Score.ToString("0.0000")));
        var found = store.Search(query, 200);
        Assert.Equal(200, found.Count);
        Assert.Equal(Of(again.Search(query, 200)), Of(found));
        Assert.DoesNotContain(found, h => h.Source.Key == "d3");
        var documents = store.SearchDocuments(query, 10, s => s.Key != "d0");
        Assert.Equal(new[] { "d1", "d2", "d4", "new" }, documents.Select(h => h.Source.Key).OrderBy(k => k));
        Assert.Equal(Of(again.SearchDocuments(query, 10, s => s.Key != "d0")), Of(documents));

        store.Delete(new[] { "new", "d0", "d1", "d2" }); // so many that they are dropped from memory
        Assert.All(store.Search(query, 50), h => Assert.Equal("d4", h.Source.Key));
    }

    /// <summary>The real model, when this computer has it (SCRINIUM_E5_MODEL, the folder with model_int8.onnx and sentencepiece.bpe.model); without it there is nothing to check.</summary>
    [Fact]
    public void TheModelFindsTheMeaningAcrossWordsAndLanguages()
    {
        var folder = Environment.GetEnvironmentVariable("SCRINIUM_E5_MODEL");
        if (string.IsNullOrEmpty(folder) || !E5Embedder.Exists(folder)) return;
        using var model = E5Embedder.Load(folder, 2);
        Assert.Equal(new long[] { 0, 35378, 8999, 2 }, model.Tokens("Hello world")); // XLM-RoBERTa's numbering
        var passages = model.Passages(new[]
        {
            "El arrendador debe devolver el depósito al inquilino en el plazo de un mes desde la entrega de las llaves.",
            "La receta de la paella valenciana lleva arroz, pollo, conejo, judía verde y garrofón.",
            "The CDC's average requirement of protein for women ages 19 to 70 is 46 grams per day.",
        });
        double Cos(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();
        var bail = model.Query("¿Cuándo me devuelven la fianza del piso?");
        Assert.True(Cos(bail, passages[0]) > Cos(bail, passages[1]));
        var protein = model.Query("¿Cuántas proteínas necesita una mujer al día?");
        Assert.True(Cos(protein, passages[2]) > Cos(protein, passages[0]));
        Assert.True(Cos(protein, passages[2]) > Cos(protein, passages[1]));
    }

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

    static string Item(string guid, string title, string body) =>
        "<item><guid>" + guid + "</guid><title>" + title + "</title><link>http://s.example/" + guid + "</link><pubDate>" + DateTimeOffset.UtcNow.AddDays(-1).ToString("R") +
        "</pubDate><description>" + WebUtility.HtmlEncode("<p>" + body + "</p>") + "</description></item>";

    ServerContext NewContext()
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), "{\"Web\":{\"Enabled\":true,\"AllowInbox\":true}}");
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        return new ServerContext(data);
    }

    [Fact]
    public async Task TheReadersArticlesAreKeptUpAndFoundByMeaning()
    {
        var url = Serve(() => "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Blog</title>" +
            Item("1", "Fianzas", "Cuando termina el contrato de alquiler el propietario devuelve la fianza al inquilino.") +
            Item("2", "Paella", "La paella valenciana lleva arroz, pollo y conejo; el arroz se cuece en el caldo.") + "</channel></rss>");
        var context = NewContext();
        context.Reader.Import(new[] { new OpmlFeed { Title = "Blog", Url = url } });
        await context.Reader.RefreshDueAsync(default);

        var semantic = context.Semantic;
        semantic.PassageVectors = texts => texts.Select(Words).ToArray();
        semantic.QueryVector = Words;
        semantic.Inbox = false;
        Assert.False(semantic.Ready);

        Assert.True(semantic.Pass(default));
        Assert.True(semantic.Ready);
        Assert.Equal((2, 2), semantic.Store.Counts());
        Assert.False(semantic.Pass(default)); // nothing changed, nothing done

        var found = await semantic.SearchAsync("¿cuándo devuelve el propietario la fianza del alquiler?", 5, default);
        Assert.Equal(1, found[0].EntryId);
        Assert.Contains("Fianzas — Blog", found[0].Title);
        Assert.Contains("inquilino", found[0].Text);

        // Only the favorites: the other goes
        context.Reader.Store.SetFavorite(2, true);
        semantic.Reader = SemanticService.ReaderFavorites;
        Assert.True(semantic.Pass(default));
        Assert.Equal((1, 1), semantic.Store.Counts());
        Assert.Equal(2, (await semantic.SearchAsync("paella con arroz", 5, default)).Single().EntryId);

        semantic.Reader = SemanticService.ReaderNone;
        semantic.Pass(default);
        Assert.Equal((0, 0), semantic.Store.Counts());
        Assert.False(semantic.Ready);
    }

    [Fact]
    public async Task TheAnswerCitesAnArticleFoundOnlyByMeaning()
    {
        var context = NewContext();
        var passages = new List<SemanticPassage>
        {
            new() { Key = "reader:7", Title = "Fianzas — Blog", EntryId = 7, Position = 0, Text = "El propietario devuelve el depósito en un mes.", Score = 0.86 },
            new() { Key = "reader:9", Title = "Paella — Blog", EntryId = 9, Position = 0, Text = "La paella lleva arroz.", Score = 0.74 },
        };
        var built = await AskService.BuildAsync(context.Catalog, Array.Empty<Scrinium.Search.IndexDefinition>(), "¿Cuándo me devuelven la fianza?", 10000, "español",
            null, null, null, default, null, passages);
        Assert.Equal(2, built.Sources.Count);
        Assert.Equal(7, built.Sources[0].EntryId);
        Assert.Contains("[1] Fianzas — Blog", built.Prompt);
        Assert.Contains("depósito", built.Prompt);
    }
}
