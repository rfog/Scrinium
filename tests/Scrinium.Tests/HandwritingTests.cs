using System.Net;
using System.Text;
using System.Text.Json;
using Scrinium.Ai;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Xunit;

/// <summary>Reading handwriting: what is sent to each provider, which model does it, the note, and finding the document by what it says.</summary>
[Collection("handwriting")]
public sealed class HandwritingTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-hand-" + Guid.NewGuid().ToString("N"));
    readonly string _base;
    static readonly byte[] Jpeg = { 0xFF, 0xD8, 1, 2, 3 };

    public HandwritingTests()
    {
        _base = Directory.CreateDirectory(Path.Combine(_dir, "base")).FullName;
        HandwritingReader.RetrySeconds = 0;
    }

    public void Dispose()
    {
        ExtractionServices.Handwriting = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    sealed class FakeVision : ILlmClient, IVisionLlmClient
    {
        public Func<int, string> Answer = _ => "";
        public int Calls;
        public string DisplayName => "fake";
        public int MaxInputChars => 1000;
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> ReadImageAsync(string system, string prompt, byte[] image, string mediaType, string model, CancellationToken ct)
        {
            Assert.Equal("image/jpeg", mediaType);
            return Task.FromResult(Answer(++Calls));
        }
    }

    static HandwritingModel Model(ILlmClient client) => new() { Client = client, Provider = LlmClientFactory.Gemini, Model = "gemini-x" };
    static Task<HandwritingResult> Read(FakeVision vision, int pages) => HandwritingReader.ReadAsync(Model(vision), pages, (_, _) => Task.FromResult(Jpeg), null, default);

    [Fact]
    public async Task TheNoteHasEachPageItsDoubtsAndTheWayBack()
    {
        var vision = new FakeVision { Answer = n => n == 1 ? "```\n**Título**\n\nEl mar [?] en calma\n```" : "[página en blanco]" };
        var result = await Read(vision, 2);
        Assert.Equal(1, result.Doubts);
        Assert.Equal("Título\n\nEl mar en calma", result.PlainText);

        var note = HandwritingReader.Note("Cuaderno", result, Model(vision), page => "scrinium://x/" + page, new DateTime(2026, 12, 19));
        Assert.Contains("## [Página 1](scrinium://x/1)", note);
        Assert.Contains("El mar [?] en calma", note);
        Assert.Contains("*(página en blanco)*", note);
        Assert.Contains("**Documento:** <scrinium://x/0>", note);
        Assert.Contains("19/12/2026", note);
    }

    [Fact]
    public async Task APageThatFailsDoesNotLoseTheOthersAndTwoInARowStop()
    {
        var one = new FakeVision { Answer = n => n == 2 ? throw new LlmException("bloqueada") : "texto" };
        var result = await Read(one, 3);
        Assert.Equal(new[] { "texto", null, "texto" }, result.Pages);
        Assert.Contains("no se pudo leer", HandwritingReader.Note("a", result, Model(one), _ => "", DateTime.Now));

        var down = new FakeVision { Answer = n => n > 1 ? throw new LlmException("sin saldo") : "texto" };
        result = await Read(down, 9);
        Assert.Equal(3, down.Calls);
        Assert.Equal(1, result.Read);

        await Assert.ThrowsAsync<LlmException>(() => Read(new FakeVision { Answer = _ => throw new LlmException("clave no válida") }, 3));
    }

    [Fact]
    public async Task ABusyServiceIsAskedAgain()
    {
        var vision = new FakeVision { Answer = n => n < 3 ? throw new LlmException("HTTP 429: despacio") : "texto" };
        Assert.Equal("texto", (await Read(vision, 1)).PlainText);
    }

    [Fact]
    public void TheModelIsTheOneChosenOrTheCloudOneAndNothingIsBehindIt()
    {
        var problems = new List<string>();
        var ai = new AiSettings { Provider = LlmClientFactory.LmStudio, LmStudioUrl = "http://127.0.0.1:1/v1", LmStudioModel = "local", GeminiModel = "gemini-y" };
        string Key(string provider) => provider == LlmClientFactory.Gemini ? "k" : "";

        var model = HandwritingReader.ModelFor(ai, Key, problems);
        Assert.True(model.IsCloud);
        Assert.Equal("gemini-y", model.Model);
        Assert.Contains("12 páginas", HandwritingReader.CloudQuestion(model, 1, 12));

        ai.TaskModels = new Dictionary<string, string> { [AiTasks.Handwriting] = AiModels.Spec(LlmClientFactory.LmStudio, "qwen") };
        model = HandwritingReader.ModelFor(ai, Key, problems);
        Assert.False(model.IsCloud);
        Assert.IsNotType<FallbackLlmClient>(model.Client);
        Assert.IsAssignableFrom<IVisionLlmClient>(model.Client);

        ai.TaskModels = new Dictionary<string, string>();
        Assert.Equal("local", HandwritingReader.ModelFor(ai, _ => "", problems).Model);
        Assert.Empty(problems);

        // Chosen without its key: an error, never another service
        ai.TaskModels[AiTasks.Handwriting] = AiModels.Spec(LlmClientFactory.Claude, "claude-x");
        Assert.Null(HandwritingReader.ModelFor(ai, Key, problems));
        Assert.NotEmpty(problems);
    }

    [Fact]
    public async Task ThePictureReachesTheLocalModel()
    {
        var port = 20000 + Random.Shared.Next(20000);
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var served = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var answer = Encoding.UTF8.GetBytes("{\"choices\":[{\"message\":{\"content\":\"El mar\"},\"finish_reason\":\"stop\"}]}");
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(answer);
            context.Response.Close();
            return body;
        });
        var ai = new AiSettings { LmStudioUrl = $"http://127.0.0.1:{port}/v1", LmStudioNativeApi = false, TaskModels = new Dictionary<string, string> { [AiTasks.Handwriting] = AiModels.Spec(LlmClientFactory.LmStudio, "qwen") } };
        var model = HandwritingReader.ModelFor(ai, _ => "", new List<string>());
        var result = await HandwritingReader.ReadAsync(model, 1, (_, _) => Task.FromResult(Jpeg), null, default);
        Assert.Equal("El mar", result.PlainText);
        using var json = JsonDocument.Parse(await served);
        Assert.Contains("data:image/jpeg;base64," + Convert.ToBase64String(Jpeg), json.RootElement.GetRawText().Replace("\\u002B", "+"));
    }

    [Fact]
    public async Task TheDocumentIsFoundByWhatItSaysAlsoAfterMovingItOrRebuilding()
    {
        var store = Path.Combine(_dir, "Manuscritos");
        ExtractionServices.Handwriting = new HandwritingStore(store);
        var file = Path.Combine(_base, "Escaneo.txt");
        File.WriteAllText(file, "texto impreso");
        var extractors = ExtractorRegistry.CreateDefault();
        var definition = new IndexDefinition { Name = "Base", BaseRoot = _base, PortableId = "{X}/base" };
        var catalog = new IndexCatalog(() => new[] { definition }, () => Path.Combine(_dir, "indexes"), new FolderIndexer(extractors), extractors, () => Path.Combine(_dir, "inbox"));
        var index = catalog.DirectoryFor(definition);

        async Task<string> Indexed(string name, bool rebuild = false)
        {
            await new FolderIndexer(extractors).UpdateAsync(definition, _base, index, rebuild, null, default);
            return IndexContentReader.TryGetContent(index, _base, Path.Combine(_base, name)) ?? "";
        }

        Assert.DoesNotContain("acantilado", await Indexed("Escaneo.txt"));

        // The file has not changed, and its text has
        ExtractionServices.Handwriting.Write(HandwritingStore.HashOf(file), "un acantilado junto al mar");
        var text = await Indexed("Escaneo.txt");
        Assert.Contains("texto impreso", text);
        Assert.Contains("acantilado", text);

        File.Move(file, Path.Combine(_base, "Cuaderno.txt"));
        Assert.Contains("acantilado", await Indexed("Cuaderno.txt"));

        ExtractionServices.Handwriting = new HandwritingStore(store); // the program started again
        Assert.Contains("acantilado", await Indexed("Cuaderno.txt", rebuild: true));

        // Annotated: other bytes, the same pages
        var annotated = Path.Combine(_dir, "anotado.txt");
        File.WriteAllText(annotated, "texto impreso y una nota");
        ExtractionServices.Handwriting.Carry(Path.Combine(_base, "Cuaderno.txt"), annotated);
        Assert.Equal("un acantilado junto al mar", ExtractionServices.Handwriting.TextFor(HandwritingStore.HashOf(annotated)));
    }
}
