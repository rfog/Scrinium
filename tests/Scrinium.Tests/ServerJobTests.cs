using System.Net;
using System.Text;
using System.Text.Json;
using Scrinium.Audio;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Server;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>The jobs of the server: a summary through a fake OpenAI-compatible model, and the refusal to capture the local network.</summary>
[Collection("server")]
public sealed class ServerJobTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "tmp-jobs-" + Guid.NewGuid().ToString("N"));
    HttpListener _model;

    public void Dispose() { try { _model?.Close(); } catch { } try { _feed?.Close(); } catch { } try { Directory.Delete(_root, true); } catch { } }

    string StartFakeModel(string answer)
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        _model = new HttpListener();
        _model.Prefixes.Add($"http://127.0.0.1:{port}/");
        _model.Start();
        _ = Task.Run(async () =>
        {
            while (_model.IsListening)
            {
                HttpListenerContext c;
                try { c = await _model.GetContextAsync(); } catch { return; }
                var json = c.Request.Url!.AbsolutePath.EndsWith("/models")
                    ? "{\"data\":[{\"id\":\"modelo-falso\"}]}"
                    : JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = answer }, finish_reason = "stop" } } });
                var bytes = Encoding.UTF8.GetBytes(json);
                c.Response.ContentType = "application/json";
                await c.Response.OutputStream.WriteAsync(bytes);
                c.Response.Close();
            }
        });
        return $"http://127.0.0.1:{port}/v1";
    }

    async Task<(ServerContext Context, ServerBackend Backend)> Start(string modelUrl, bool cloudFallback = false)
    {
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            Web = new { Enabled = true, AllowInbox = true, AllowUploads = true },
            Ai = new { Provider = "LmStudio", LmStudioNativeApi = false, LmStudioUrl = modelUrl, LmStudioModel = "modelo-falso", Language = "español" },
            CloudFallback = cloudFallback,
        }));
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        var context = new ServerContext(data);
        Directory.CreateDirectory(context.InboxPath);
        return (context, new ServerBackend(context, null));
    }

    static async Task<WebJobSnapshot> Finished(Scrinium.Remote.IJobBackend backend, string id)
    {
        var version = 0;
        for (var i = 0; i < 100; i++)
        {
            var job = await backend.WaitForChangeAsync(id, version, TimeSpan.FromSeconds(5), default);
            if (job.State is "done" or "failed" or "cancelled") return new WebJobSnapshot(job.State, job.Result, job.Error);
            version = job.Version;
        }
        throw new TimeoutException();
    }

    sealed record WebJobSnapshot(string State, string Result, string Error);

    [Fact]
    public async Task SummarizeMakesARelatedNoteInTheInbox()
    {
        var url = StartFakeModel("# Contrato\n\n**URL:** \n\n> Un contrato de alquiler.\n\n## Resumen detallado\nLa fianza se devuelve en un mes.");
        var (context, backend) = await Start(url);
        var file = Path.Combine(context.InboxPath, "contrato.txt");
        File.WriteAllText(file, string.Concat(Enumerable.Repeat("La fianza del alquiler se devuelve en el plazo de un mes desde la entrega de llaves. ", 6)));

        var job = backend.Start("summarize", file, "");
        var done = await Finished(backend, job.Id);
        Assert.True(done.State == "done", done.Error);
        Assert.Equal("contrato - resumen.md", done.Result);
        var note = File.ReadAllText(Path.Combine(context.InboxPath, done.Result));
        Assert.Contains("fianza", note);
        Assert.Contains(context.Relations.DerivativesOf(file), d => d.Kind == "resumen");
    }

    [Fact]
    public async Task ASummaryOfASavedPageEndsWithBothLinks()
    {
        const string page = "https://example.com/contrato";
        var url = StartFakeModel("# Contrato\n\n**URL:** scrinium://doc/copiado-por-el-modelo\n\n> Un contrato de alquiler.");
        var (context, backend) = await Start(url);
        var file = Path.Combine(context.InboxPath, "contrato.md");
        File.WriteAllText(file, "---\nurl: " + page + "\n---\n\n" + string.Concat(Enumerable.Repeat("La fianza del alquiler se devuelve en el plazo de un mes desde la entrega de llaves. ", 6)));

        var done = await Finished(backend, backend.Start("summarize", file, "").Id);
        Assert.True(done.State == "done", done.Error);
        var note = File.ReadAllText(Path.Combine(context.InboxPath, done.Result));
        Assert.DoesNotContain("copiado-por-el-modelo", note);
        var link = Scrinium.Core.DocLinks.Url(context.Relations, file);
        var text = note.IndexOf("Un contrato de alquiler", StringComparison.Ordinal);
        Assert.True(text < note.IndexOf("**Documento:** <" + link + ">", StringComparison.Ordinal));
        Assert.True(note.IndexOf("**Documento:**", StringComparison.Ordinal) < note.IndexOf("**URL:** " + page, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AskAnswersFromTheIndexedDocumentsAndCitesThem()
    {
        var url = StartFakeModel("La fianza se devuelve en un mes desde la entrega de llaves [1].");
        var (context, backend) = await Start(url);
        File.WriteAllText(Path.Combine(context.InboxPath, "contrato.txt"),
            string.Concat(Enumerable.Repeat("La fianza del alquiler se devuelve en el plazo de un mes desde la entrega de llaves. ", 6)));
        await context.Catalog.UpdateAsync(context.Catalog.Definitions().First(d => d.PortableId == "{Inbox}"), false, null, default);

        Assert.Contains("ask", backend.JobKinds);
        Assert.Throws<InvalidOperationException>(() => backend.Start("ask", null, "", "  "));
        var done = await Finished(backend, backend.Start("ask", null, "", "¿Cuándo se devuelve la fianza?").Id);
        Assert.True(done.State == "done", done.Error);
        Assert.Contains("[1]", done.Result);
        Assert.Contains("contrato.txt", done.Result);
    }

    [Fact]
    public async Task AskAboutOneDocumentReadsItWithoutSearching()
    {
        var url = StartFakeModel("Se devuelve en un mes [1].");
        var (context, backend) = await Start(url);
        // Not indexed and with no word of the question: only this file is read
        var file = Path.Combine(context.InboxPath, "contrato.txt");
        File.WriteAllText(file, string.Concat(Enumerable.Repeat("El depósito se reintegra en el plazo de un mes desde la entrega de llaves. ", 6)));

        var done = await Finished(backend, backend.Start("ask", file, "", "¿Cuándo se devuelve la fianza?").Id);
        Assert.True(done.State == "done", done.Error);
        Assert.StartsWith("Se devuelve en un mes [1].", done.Result);
        Assert.Contains("modelo-falso", done.Result);
    }

    [Fact]
    public async Task AskOnlineNeedsACloudKeyAndNeverFallsToTheLocalModel()
    {
        var url = StartFakeModel("No debería responder.");
        var (context, backend) = await Start(url);
        var file = Path.Combine(context.InboxPath, "contrato.txt");
        File.WriteAllText(file, "La fianza se devuelve en un mes.");

        Assert.Null(backend.OnlineAskModel);
        var done = await Finished(backend, backend.Start("ask", file, "", "¿Cuándo se devuelve la fianza?", null, true).Id);
        Assert.Equal("failed", done.State);
        Assert.Contains("clave", done.Error);

        PlatformServices.Secrets.Set("claude-key", "clave-de-prueba");
        Assert.Equal("Claude · claude-sonnet-5-5", backend.OnlineAskModel);

        // The key is for that question alone: what the server does by itself never sees it, so nothing falls back to the cloud
        Assert.Null(context.Secret("Claude"));
        Assert.Equal("clave-de-prueba", context.OnlineSecret("Claude"));
        var local = await Finished(backend, backend.Start("ask", file, "", "¿Cuándo se devuelve la fianza?").Id);
        Assert.True(local.State == "done", local.Error);
        Assert.Contains("modelo-falso", local.Result);
    }

    /// <summary>A Claude that answers on this computer; returns its address and how many questions it got.</summary>
    (string Url, Func<int> Asked) StartFakeClaude(string answer)
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _feed = listener; // closed with the test
        var asked = 0;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch { return; }
                Interlocked.Increment(ref asked);
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = answer } } }));
                c.Response.ContentType = "application/json";
                await c.Response.OutputStream.WriteAsync(bytes);
                c.Response.Close();
            }
        });
        return ($"http://127.0.0.1:{port}/v1", () => Volatile.Read(ref asked));
    }

    [Fact]
    public async Task WithTheCloudFallbackOnASummaryGoesToTheCloudWhenLmStudioIsAway()
    {
        int dead;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); dead = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var claude = StartFakeClaude("# Contrato\n\n> Resumido en la nube.\n\n## Resumen detallado\nLa fianza se devuelve en un mes.");
        Scrinium.Ai.LlmClientFactory.CloudBaseUrlForTests = claude.Url;
        try
        {
            // Off (as it comes): the key is there, but nothing the server does by itself goes to the cloud
            var (context, backend) = await Start($"http://127.0.0.1:{dead}/v1");
            PlatformServices.Secrets.Set("claude-key", "clave-de-prueba");
            var file = Path.Combine(context.InboxPath, "contrato.txt");
            File.WriteAllText(file, string.Concat(Enumerable.Repeat("La fianza del alquiler se devuelve en el plazo de un mes desde la entrega de llaves. ", 6)));
            Assert.False(context.CloudFallback);
            var off = await Finished(backend, backend.Start("summarize", file, "").Id);
            Assert.Equal("failed", off.State);
            Assert.Equal(0, claude.Asked());

            // On: LM Studio does not answer, so the cloud model does the job
            (context, backend) = await Start($"http://127.0.0.1:{dead}/v1", cloudFallback: true);
            Assert.True(context.CloudFallbackReady);
            var on = await Finished(backend, backend.Start("summarize", file, "").Id);
            Assert.True(on.State == "done", on.Error);
            Assert.Contains("Resumido en la nube", File.ReadAllText(Path.Combine(context.InboxPath, on.Result)));
            Assert.True(claude.Asked() > 0);
        }
        finally { Scrinium.Ai.LlmClientFactory.CloudBaseUrlForTests = null; }
    }

    [Fact]
    public async Task WithTheCloudFallbackOnLmStudioStillGoesFirstWhenItAnswers()
    {
        var url = StartFakeModel("# Contrato\n\n> Resumido en local.\n\n## Resumen detallado\nLa fianza se devuelve en un mes.");
        var claude = StartFakeClaude("No debería responder.");
        Scrinium.Ai.LlmClientFactory.CloudBaseUrlForTests = claude.Url;
        try
        {
            var (context, backend) = await Start(url, cloudFallback: true);
            PlatformServices.Secrets.Set("claude-key", "clave-de-prueba");
            var file = Path.Combine(context.InboxPath, "contrato.txt");
            File.WriteAllText(file, string.Concat(Enumerable.Repeat("La fianza del alquiler se devuelve en el plazo de un mes desde la entrega de llaves. ", 6)));
            var done = await Finished(backend, backend.Start("summarize", file, "").Id);
            Assert.True(done.State == "done", done.Error);
            Assert.Contains("Resumido en local", File.ReadAllText(Path.Combine(context.InboxPath, done.Result)));
            Assert.Equal(0, claude.Asked());
        }
        finally { Scrinium.Ai.LlmClientFactory.CloudBaseUrlForTests = null; }
    }

    [Fact]
    public async Task AskWithNoRelatedDocumentsSaysSo()
    {
        var url = StartFakeModel("No sé.");
        var (context, backend) = await Start(url);
        await context.Catalog.UpdateAsync(context.Catalog.Definitions().First(d => d.PortableId == "{Inbox}"), false, null, default);
        var done = await Finished(backend, backend.Start("ask", null, "", "¿Qué dice sobre los dinosaurios?").Id);
        Assert.Equal("failed", done.State);
        Assert.Contains("No encontré", done.Error);
    }

    string StartFakeFeed()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var feed = new HttpListener();
        feed.Prefixes.Add($"http://127.0.0.1:{port}/");
        feed.Start();
        _feed = feed;
        var body = string.Concat(Enumerable.Repeat("Este artículo habla de la fianza de un alquiler y de cuándo debe devolverse al inquilino. ", 8));
        var xml = "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Prueba</title>" +
                  "<item><guid>uno</guid><title>Primer artículo</title><link>http://example.com/uno</link><pubDate>Fri, 30 Oct 2026 10:00:00 GMT</pubDate><description>" + System.Net.WebUtility.HtmlEncode("<p>" + body + "</p>") + "</description></item>" +
                  "<item><guid>dos</guid><title>Segundo artículo</title><link>http://example.com/dos</link><pubDate>Sat, 31 Oct 2026 10:00:00 GMT</pubDate><description>" + System.Net.WebUtility.HtmlEncode("<p>" + body + "<script>alert(1)</script></p>") + "</description></item></channel></rss>";
        _ = Task.Run(async () =>
        {
            while (feed.IsListening)
            {
                HttpListenerContext c;
                try { c = await feed.GetContextAsync(); } catch { return; }
                var bytes = Encoding.UTF8.GetBytes(xml);
                c.Response.ContentType = "application/rss+xml";
                await c.Response.OutputStream.WriteAsync(bytes);
                c.Response.Close();
            }
        });
        return $"http://127.0.0.1:{port}/feed.xml";
    }

    HttpListener _feed;

    [Fact]
    public async Task OnlyTheReaderOffersFeedJobsAndTheOldListMeansNothing()
    {
        var model = StartFakeModel("# Resumen\n\nLa fianza se devuelve al terminar el contrato.");
        var feedUrl = StartFakeFeed();
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            Web = new { Enabled = true, AllowInbox = true },
            Ai = new { Provider = "LmStudio", LmStudioNativeApi = false, LmStudioUrl = model, LmStudioModel = "modelo-falso", Language = "español" },
            Feeds = new[] { new { Name = "De antes", Url = feedUrl } }, // what a machine.json may still have
        }));
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        var context = new ServerContext(data);
        var backend = new ServerBackend(context, null);
        Assert.DoesNotContain("feed-summary", backend.JobKinds);

        context.Reader.Import(new[] { new Scrinium.Feeds.OpmlFeed { Title = "Pruebas", Url = feedUrl } });
        await context.Reader.RefreshDueAsync(default);
        Assert.Contains("feed-summary", backend.JobKinds);
        Assert.Throws<InvalidOperationException>(() => backend.Start("feed-summary", null, "", null, "no-existe"));

        var done = await Finished(backend, backend.Start("feed-summary", null, "", null, "reader:1").Id);
        Assert.True(done.State == "done", done.Error);
        Assert.Contains("fianza", done.Result);
    }

    [Fact]
    public async Task WhatTheWebLeavesInTheInboxIsNotAChangeFromOutside()
    {
        var (context, backend) = await Start("http://127.0.0.1:9/v1");
        PlatformServices.RecycleBin = new TrashFolder(context.DataDir);
        Directory.CreateDirectory(context.InboxPath);
        File.WriteAllText(Path.Combine(context.InboxPath, "de antes.txt"), "x");
        VerifyResult Verify() => FileVerifier.Verify("Inbox", context.InboxPath, null, default, context.Catalog.Journal);
        Assert.True(Verify().BaselineCreated);

        await backend.SaveNoteAsync("Una nota", "", "Texto", "");
        await backend.RecycleFromInboxAsync("de antes.txt");
        File.WriteAllText(Path.Combine(context.InboxPath, "de fuera.txt"), "x");

        var result = Verify();
        Assert.Equal("de fuera.txt", Assert.Single(result.Changes).Relative);
        Assert.Equal(2, result.Own.Count);
    }

    [Fact]
    public async Task AnnotatedPdfReplacesTheOriginalKeepsTheOldOneAndRefusesOtherData()
    {
        var (context, backend) = await Start("http://127.0.0.1:9/v1");
        var pdf = Path.Combine(context.InboxPath, "informe.pdf");
        File.WriteAllBytes(pdf, Encoding.ASCII.GetBytes("%PDF-1.4\noriginal\n"));
        var edit = (Scrinium.Remote.IPdfEditBackend)backend;

        var annotated = Encoding.ASCII.GetBytes("%PDF-1.4\noriginal\nanotado\n");
        await edit.ReplacePdfAsync(pdf, new MemoryStream(annotated), annotated.Length);
        Assert.Equal(annotated, File.ReadAllBytes(pdf));
        var backup = Directory.GetFiles(Path.Combine(context.DataDir, "PdfBackups"), "* - informe.pdf").Single();
        Assert.Equal("%PDF-1.4\noriginal\n", File.ReadAllText(backup));

        var notPdf = Encoding.ASCII.GetBytes("esto no es un pdf");
        await Assert.ThrowsAsync<InvalidOperationException>(() => edit.ReplacePdfAsync(pdf, new MemoryStream(notPdf), notPdf.Length));
        await Assert.ThrowsAsync<InvalidOperationException>(() => edit.ReplacePdfAsync(pdf, new MemoryStream(annotated), annotated.Length + 10)); // cut short
        Assert.Equal(annotated, File.ReadAllBytes(pdf));
        Assert.Empty(Directory.GetFiles(context.InboxPath, "~*"));
    }

    [Fact]
    public async Task TranslateKeepsTheFormatAndRelatesTheCopy()
    {
        var url = StartFakeModel("[\"Esta es la primera frase del documento, traducida al español para la prueba del servidor.\"]");
        var (context, backend) = await Start(url);
        var file = Path.Combine(context.InboxPath, "notes.md");
        File.WriteAllText(file, "This is the first sentence of the document, written in English so that it gets translated by the server test.\n");

        var done = await Finished(backend, backend.Start("translate", file, "").Id);
        Assert.True(done.State == "done", done.Error);
        Assert.Equal("notes_ES.md", done.Result);
        var text = File.ReadAllText(Path.Combine(context.InboxPath, done.Result));
        Assert.Contains("español", text);
        Assert.Contains("traducido", text); // the closing note
        Assert.Contains(context.Relations.DerivativesOf(file), d => d.Kind == "traducción");
        Assert.Throws<InvalidOperationException>(() => backend.Start("translate", Path.Combine(context.InboxPath, "x.docx"), ""));

        var pdf = Path.Combine(context.InboxPath, "notes.pdf");
        File.WriteAllBytes(pdf, LaminaTextTests.Pdf("BT /F1 10 Tf 40 700 Td (This is the first sentence of the document, written in English so that it is translated.) Tj ET"));
        done = await Finished(backend, backend.Start("translate", pdf, "").Id);
        Assert.True(done.State == "done", done.Error);
        Assert.Equal("notes_ES.pdf", done.Result);
        Assert.Contains(context.Relations.DerivativesOf(pdf), d => d.Kind == "traducción");
        File.WriteAllBytes(pdf, LaminaTextTests.Pdf("BT /F1 10 Tf 3 Tr 40 700 Td (A page that was scanned) Tj ET"));
        done = await Finished(backend, backend.Start("translate", pdf, "").Id);
        Assert.Contains("son imágenes", done.Error);
    }

    [Fact]
    public async Task EpubIsOfferedOnlyWithCalibre()
    {
        var (context, backend) = await Start("http://127.0.0.1:1/v1");
        var hasCalibre = backend.JobKinds.Contains("epub");
        var file = Path.Combine(context.InboxPath, "libro.md");
        File.WriteAllText(file, "# Libro\n\nUn capítulo de prueba.\n");
        if (!hasCalibre) { Assert.Throws<InvalidOperationException>(() => backend.Start("epub", file, "")); return; }
        var done = await Finished(backend, backend.Start("epub", file, "").Id);
        Assert.True(done.State == "done", done.Error);
        Assert.True(File.Exists(Path.Combine(context.InboxPath, "libro.epub")));
        Assert.Contains(context.Relations.DerivativesOf(file), d => d.Kind == "epub");
    }

    [Fact]
    public async Task OcrIsOfferedOnlyWithTesseractAndMakesAPdfInTheInbox()
    {
        if (OperatingSystem.IsWindows()) return; // the fake program is a shell script
        var (context, backend) = await Start("http://127.0.0.1:1/v1");
        var image = Path.Combine(context.InboxPath, "escaneo.png");
        File.WriteAllBytes(image, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var fake = Path.Combine(bin, "tesseract");
        File.WriteAllText(fake, "#!/bin/sh\nif [ \"$1\" = \"--list-langs\" ]; then echo 'List of available languages (2):'; echo spa; echo eng; exit 0; fi\nprintf '%%PDF-1.4 falso' > \"$2.pdf\"\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, Directory.GetDirectories(_root, "nada").Concat(new[] { _root + "/solo-vacio" })));
            Assert.DoesNotContain("ocr", backend.JobKinds);
            Assert.Throws<InvalidOperationException>(() => backend.Start("ocr", image, ""));

            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
            Assert.Contains("ocr", backend.JobKinds);
            var done = await Finished(backend, backend.Start("ocr", image, "").Id);
            Assert.True(done.State == "done", done.Error);
            Assert.Equal("escaneo - OCR.pdf", done.Result);
            Assert.StartsWith("%PDF", File.ReadAllText(Path.Combine(context.InboxPath, done.Result)));
            Assert.Contains(context.Relations.DerivativesOf(image), d => d.Kind == "ocr");
            Assert.Throws<InvalidOperationException>(() => backend.Start("ocr", Path.Combine(context.InboxPath, "x.txt"), ""));
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }
    }

    [Fact]
    public async Task TranscribeIsNotOfferedWithoutTheWhisperModel()
    {
        var (context, backend) = await Start("http://127.0.0.1:1/v1");
        // A Mac with Homebrew's tools would otherwise have a model in the system folders
        AudioTools.UseSystemFolders = false;
        try
        {
            Assert.DoesNotContain("transcribe", backend.JobKinds);
            var audio = Path.Combine(context.InboxPath, "nota.m4a");
            File.WriteAllBytes(audio, new byte[10]);
            Assert.Throws<InvalidOperationException>(() => backend.Start("transcribe", audio, ""));
            Assert.Throws<InvalidOperationException>(() => backend.Start("transcribe", Path.Combine(context.InboxPath, "x.txt"), ""));
        }
        finally { AudioTools.UseSystemFolders = true; }
    }

    [Fact]
    public async Task DeletingADocumentLeavesItsSummaryWithoutTheLink()
    {
        var (context, backend) = await Start(StartFakeModel("Resumen de prueba."));
        PlatformServices.RecycleBin = new TrashFolder(context.DataDir); // not the one another test happened to leave
        var pdf = Path.Combine(context.InboxPath, "Las legiones.html");
        File.WriteAllText(pdf, "<html><head><link rel=\"canonical\" href=\"https://ejemplo.com/legiones\"></head><body><p>" + string.Join(" ", Enumerable.Repeat("texto de las legiones", 60)) + "</p></body></html>");
        var job = await Finished(backend, backend.Start("summarize", pdf, "").Id);
        Assert.Equal("done", job.State);
        var summary = Path.Combine(context.InboxPath, job.Result);
        var id = context.Relations.IdsFor(new[] { pdf })[pdf];
        var before = File.ReadAllText(summary);
        Assert.Contains("**Documento:** <scrinium://doc/" + id + ">", before);
        var old = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetCreationTimeUtc(summary, old);
        File.SetLastWriteTimeUtc(summary, old);

        await backend.RecycleFromInboxAsync("Las legiones.html");
        var after = File.ReadAllText(summary);
        Assert.DoesNotContain("scrinium://", after);
        Assert.DoesNotContain("Documento:", after);
        Assert.Contains("Resumen de prueba.", after);
        Assert.StartsWith("---", after);
        Assert.Equal(old, File.GetLastWriteTimeUtc(summary));
        if (OperatingSystem.IsWindows()) Assert.Equal(old, File.GetCreationTimeUtc(summary));
    }

    [Fact]
    public async Task MovingADocumentKeepsTheLinkOfItsSummary()
    {
        var (context, _) = await Start("http://127.0.0.1:1/v1");
        string origin = Path.Combine(context.InboxPath, "a.pdf"), moved = Path.Combine(context.InboxPath, "b.pdf"), summary = Path.Combine(context.InboxPath, "a - resumen.md");
        File.WriteAllText(origin, "x");
        var link = DocLinks.Url(context.Relations, origin);
        File.WriteAllText(summary, "**Documento:** <" + link + ">\n");
        context.Relations.Add(summary, origin, "resumen");
        File.Move(origin, moved);
        context.Relations.Moved(new[] { (origin, moved) });
        Assert.Contains(link, File.ReadAllText(summary));
        context.Relations.Moved(new[] { (moved, Path.Combine(_root, "no-esta", "b.pdf")) }); // moved where it cannot be seen: not a deletion
        Assert.Contains(link, File.ReadAllText(summary));
    }

    [Fact]
    public void OnlyTheLinksToTheDeletedDocumentGo()
    {
        const string id = "1d1b79c5-5756-4aaa-9069-e9eb45b42394", other = "2d1b79c5-5756-4aaa-9069-e9eb45b42394";
        var text = "---\r\ntitulo: \"x\"\r\nurl: https://ejemplo.com/\r\ndocumento: scrinium://doc/" + id + "\r\nfuente: Documento\r\n---\r\n\r\nVer [la página 3](scrinium://doc/" + id + "#page=3) y [otro](scrinium://doc/" + other + ").\r\n\r\n**Documento:** <scrinium://doc/" + id + ">\r\n\r\n**URL:** https://ejemplo.com/\r\n\r\n---\r\npie\r\n";
        Assert.Equal("---\r\ntitulo: \"x\"\r\nurl: https://ejemplo.com/\r\nfuente: Documento\r\n---\r\n\r\nVer la página 3 y [otro](scrinium://doc/" + other + ").\r\n\r\n**URL:** https://ejemplo.com/\r\n\r\n---\r\npie\r\n", DeadLinks.Remove(text, id));
        Assert.Equal("---\ntitulo: x\nfuente: y\n---\n", DeadLinks.Remove("---\ntitulo: x\nurl: scrinium://doc/" + id + "\nfuente: y\n---\n", id)); // a document with no page: its link is the «url»
    }

    /// <summary>Tools that are only there by name: enough for the job to be queued (it fails later, which these tests do not look at).</summary>
    static void FakeAudioTools(ServerContext context)
    {
        var tools = AudioTools.DefaultToolsFolder(context.DataDir);
        Directory.CreateDirectory(Path.Combine(tools, "models"));
        File.WriteAllText(Path.Combine(tools, "ffmpeg" + (OperatingSystem.IsWindows() ? ".exe" : "")), "");
        File.WriteAllText(Path.Combine(tools, "models", "ggml-large-v3-turbo.bin"), "");
    }

    static Task<string> Upload(ServerBackend backend, string name) => backend.SaveUploadAsync(name, new MemoryStream(new byte[10]), 10, "audio/mp4");

    [Fact]
    public async Task AVoiceNoteFromTheWebIsTranscribedAndOtherUploadsAreNot()
    {
        var (context, backend) = await Start("http://127.0.0.1:1/v1");
        FakeAudioTools(context);
        await Upload(backend, "entrevista.m4a");
        await Upload(backend, "Nota de voz de Ana.txt");
        Assert.Empty(context.Jobs.List());
        var name = await Upload(backend, "Nota de voz 2026-12-19 13.22.m4a");
        var job = Assert.Single(context.Jobs.List());
        Assert.Equal("transcribe", job.Kind);
        Assert.Contains(name, job.Title);
    }

    [Theory]
    [InlineData("""{ "Audio": { "TranscribeNotes": false }, """)] // the user does not want them transcribed
    [InlineData("""{ "Rules": { "Items": [ { "Name": "Voz", "Enabled": true, "AutoRun": true, "Extensions": "m4a", "Action": "Transcribe" } ] }, """)] // a rule of the app already does it
    public async Task AVoiceNoteIsLeftAloneWhenSwitchedOffOrARuleDoesIt(string extra)
    {
        await Start("http://127.0.0.1:1/v1");
        var machine = Path.Combine(_root, "data", "machine.json");
        File.WriteAllText(machine, extra + File.ReadAllText(machine).TrimStart()[1..]);
        var context = new ServerContext(Path.Combine(_root, "data"));
        FakeAudioTools(context);
        await Upload(new ServerBackend(context, null), "Nota de voz 2026-12-19 13.22.m4a");
        Assert.Empty(context.Jobs.List());
    }

    [Fact]
    public async Task AVoiceNoteIsSavedEvenWithoutTheWhisperModel()
    {
        var (context, backend) = await Start("http://127.0.0.1:1/v1");
        AudioTools.UseSystemFolders = false;
        try
        {
            var name = await Upload(backend, "Nota de voz 2026-12-19 13.22.m4a");
            Assert.True(File.Exists(Path.Combine(context.InboxPath, name)));
            Assert.Empty(context.Jobs.List());
        }
        finally { AudioTools.UseSystemFolders = true; }
    }

    [Fact]
    public void TheTranscriptionNoteHasItsHeaderSummaryAndText()
    {
        var note = Scrinium.Audio.TranscriptionDocument.Build("nota.m4a", "servidor", new DateTime(2026, 10, 31, 9, 5, 0), 75, "ggml-x.bin", "Transcripción — nota", " hola mundo ", "Un saludo.");
        Assert.StartsWith("---\naudio: \"nota.m4a\"\norigen: servidor\nfecha: 2026-10-31 09:05\nduracion: 01:15\nmodelo: ggml-x.bin\n---\n\n# Transcripción — nota\n\n## Resumen\n\nUn saludo.", note);
        Assert.EndsWith("## Transcripción\n\nhola mundo\n", note);
        Assert.DoesNotContain("## Resumen", Scrinium.Audio.TranscriptionDocument.Build("a", "o", DateTime.Now, 1, "m", "h", "t", ""));
    }

    [Fact]
    public async Task SummarizingShortTextOrWithoutAModelFailsWithAReason()
    {
        var (context, backend) = await Start("http://127.0.0.1:1/v1");
        var file = Path.Combine(context.InboxPath, "corto.txt");
        File.WriteAllText(file, "poco");
        var done = await Finished(backend, backend.Start("summarize", file, "").Id);
        Assert.Equal("failed", done.State);
        Assert.Contains("suficiente", done.Error);
    }

    [Fact]
    public async Task CaptureRefusesTheLocalNetwork()
    {
        var (_, backend) = await Start("http://127.0.0.1:1/v1");
        var done = await Finished(backend, backend.Start("capture", null, "http://127.0.0.1:9/pagina").Id);
        Assert.Equal("failed", done.State);
        Assert.Contains("red local", done.Error);
        Assert.Throws<InvalidOperationException>(() => backend.Start("capture", null, ""));
        Assert.Throws<InvalidOperationException>(() => backend.Start("unknown", null, ""));
    }

    [Theory]
    [InlineData("127.0.0.1", true)] [InlineData("10.1.2.3", true)] [InlineData("192.168.1.5", true)] [InlineData("172.20.0.1", true)]
    [InlineData("169.254.1.1", true)] [InlineData("100.64.0.1", true)] [InlineData("::1", true)] [InlineData("fd00::1", true)] [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("8.8.8.8", false)] [InlineData("172.32.0.1", false)] [InlineData("93.184.216.34", false)] [InlineData("2606:4700::1111", false)]
    public void PrivateAddressesAreRecognised(string address, bool isPrivate) =>
        Assert.Equal(isPrivate, SafeWeb.IsPrivate(IPAddress.Parse(address)));
}
