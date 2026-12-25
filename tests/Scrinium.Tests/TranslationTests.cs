using System.Text.Json;
using Scrinium.Ai;
using Scrinium.Core;
using Scrinium.Feeds;
using Xunit;

/// <summary>Translating long texts: what a bad answer costs, and going on where a translation stopped.</summary>
public sealed class TranslationTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "scrinium-translation-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_folder, true); } catch (DirectoryNotFoundException) { } }

    /// <summary>A model that translates every numbered line unless the test says otherwise.</summary>
    sealed class Model : ILlmClient, IBoundedLlmClient
    {
        public Func<int, Dictionary<int, string>, string> Answer; // request number (from 1), what it was sent; null = translate it
        public readonly List<Dictionary<int, string>> Requests = new();
        public readonly List<string> Prompts = new(), Systems = new();
        public string DisplayName => "Falso";
        public int MaxInputChars => 24_000;
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct) => CompleteBoundedAsync(system, prompt, model, temperature, 0, ct);

        public Task<string> CompleteBoundedAsync(string system, string prompt, string model, double temperature, int maxOutputTokens, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var sent = FeedTranslationPrompt.ParseNumbered(prompt);
            Requests.Add(sent); Prompts.Add(prompt); Systems.Add(system);
            return Task.FromResult(Answer?.Invoke(Requests.Count, sent) ?? Lines(sent));
        }

        public static string Lines(IEnumerable<KeyValuePair<int, string>> sent) => string.Join("\n", sent.Select(s => "[" + (s.Key + 1) + "] " + Spanish(s.Value)));
    }

    static string English(int i) => "This is the paragraph number " + i + " of the book, and it is about the ship that was in the harbour with all of the men on it.";
    static string Spanish(string text) => "Traducido: " + text.Replace("This is the paragraph number", "este es el párrafo número").Replace("of the book, and it is about the ship that was in the harbour with all of the men on it", "del libro y trata del barco que estaba en el puerto con todos los hombres a bordo");
    static List<string> Book(int paragraphs) => Enumerable.Range(1, paragraphs).Select(English).ToList();

    Task<FeedTranslator.SegmentsResult> Run(ILlmClient model, List<string> text, string template = null, CancellationToken ct = default, List<string> log = null) =>
        FeedTranslator.TranslateSegmentsAsync(model, "m", template, 0.3, text, ct, null, log == null ? null : log.Add, _folder);

    int Kept => Directory.Exists(_folder) ? Directory.GetFiles(_folder).Length : 0;

    [Fact]
    public async Task AnAnswerCutShortCostsOnlyWhatDidNotArrive()
    {
        var model = new Model();
        model.Answer = (n, sent) => n == 2
            ? throw new LlmException("se cortó") { AnswerProblem = true, Partial = Model.Lines(sent.Take(10)) + "\n[11] bla bla bla bla" }
            : null;
        var text = Book(300);
        var result = await Run(model, text);

        Assert.Null(result.Failure);
        Assert.Equal(0, result.Untranslated);
        Assert.Equal(text.Select(Spanish), result.Translated);
        var again = model.Requests.Skip(1).SelectMany(r => r.Values).GroupBy(t => t).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.DoesNotContain(model.Requests[1][0], again); // the ten that came whole are not asked again
        Assert.Contains(model.Requests[1][10], again);      // the one it was writing is
        Assert.Equal(0, Kept);
    }

    [Fact]
    public async Task ShortTextsTheModelForgotAreAskedAgainOnce()
    {
        // The cells of a table, left as they were; the names among them stay so
        var model = new Model();
        model.Answer = (_, sent) => string.Join("\n", sent.Select(s => "[" + (s.Key + 1) + "] " + (model.Requests.Count > 1 && s.Value == "Whale oil" ? "Aceite de ballena" : s.Value.Length < 40 ? s.Value : Spanish(s.Value))));
        var result = await Run(model, new List<string> { English(1), "Black Rock", "Whale oil" });
        Assert.Equal(new[] { Spanish(English(1)), "Black Rock", "Aceite de ballena" }, result.Translated);
        Assert.Equal(0, result.Untranslated);
        Assert.Equal(2, model.Requests.Count);

        model.Requests.Clear();
        await Run(model, new List<string> { English(2), "Black Rock", "Cape Desire" });
        Assert.Single(model.Requests); // only names: nothing to ask
    }

    [Fact]
    public async Task ManyBadAnswersInALongTextDoNotStopIt()
    {
        var model = new Model();
        model.Answer = (n, sent) => sent.Count > 1 && n % 2 == 0 ? "no sé qué hacer" : null; // far more than twelve
        var text = Book(3000);
        var result = await Run(model, text);
        Assert.Null(result.Failure);
        Assert.Equal(text.Select(Spanish), result.Translated);
    }

    [Fact]
    public async Task AModelThatNeverGetsTheFormatIsGivenUp()
    {
        var model = new Model { Answer = (_, _) => "Aquí tienes la traducción: no sé." };
        var result = await Run(model, Book(300));
        Assert.Contains("formato esperado", result.Failure);
        Assert.Equal(12, model.Requests.Count);
    }

    [Fact]
    public async Task WhatWasTranslatedIsNotLostWhenTheModelGoesAway()
    {
        var text = Book(300);
        var first = new Model { Answer = (n, _) => n == 4 ? throw new LlmException("No se pudo conectar") : null };
        var stopped = await Run(first, text);
        Assert.Contains("queda guardado", stopped.Failure);
        Assert.Equal(1, Kept);

        var second = new Model();
        var result = await Run(second, text);
        Assert.Equal(text.Select(Spanish), result.Translated);
        Assert.Empty(second.Requests.SelectMany(r => r.Values).Intersect(first.Requests.Take(3).SelectMany(r => r.Values)));
        Assert.Equal(0, Kept);
    }

    [Fact]
    public async Task CancellingKeepsItToo()
    {
        using var cancel = new CancellationTokenSource();
        var model = new Model { Answer = (n, sent) => { if (n == 2) cancel.Cancel(); return null; } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(model, Book(300), ct: cancel.Token));
        Assert.Equal(1, Kept);
    }

    [Fact]
    public async Task APageThatIsOneSegmentGoesInPiecesAndComesBackWhole()
    {
        var page = string.Join(" ", Book(60));
        var model = new Model();
        var result = await Run(model, new List<string> { page });
        Assert.All(model.Requests.SelectMany(r => r.Values), piece => Assert.True(piece.Length <= SegmentTranslator.MaxPieceChars && piece.EndsWith('.')));
        Assert.Equal(page, string.Join(" ", model.Requests.SelectMany(r => r.Values)));
        Assert.Equal(60, result.Translated[0].Split("este es el párrafo").Length - 1);
    }

    [Fact]
    public void PiecesAreCutBetweenWordsWithoutSentencesAndAnywhereWithoutWords()
    {
        var words = string.Join(" ", Enumerable.Repeat("palabra", 900));
        Assert.Equal(words, string.Join(" ", SegmentTranslator.Split(words)));
        var solid = new string('字', 4000);
        Assert.Equal(solid, string.Concat(SegmentTranslator.Split(solid)));
        Assert.Empty(SegmentTranslator.Split(""));
    }

    [Fact]
    public async Task TheOriginalAgainIsNotATranslation()
    {
        var text = Book(3);
        var model = new Model { Answer = (_, sent) => string.Join("\n", sent.Select(s => "[" + (s.Key + 1) + "] " + (s.Value.Contains("number 2") ? s.Value : Spanish(s.Value)))) };
        var result = await Run(model, text);
        Assert.Equal(1, result.Untranslated);
        Assert.Null(result.Translated[1]);
        Assert.Equal(Spanish(text[0]), result.Translated[0]);
    }

    [Fact]
    public async Task ATranslationThatGoesRoundInCirclesIsAskedAgain()
    {
        var text = new List<string> { string.Join(" ", Book(5)) };
        var model = new Model { Answer = (n, _) => n == 1 ? "[1] " + string.Join(" ", Enumerable.Repeat("en noviembre se instala en París para estudiar leyes y escribir.", 12)) : null };
        var result = await Run(model, text);
        Assert.Equal(2, model.Requests.Count);
        Assert.Equal(0, result.Untranslated);
        Assert.DoesNotContain("noviembre", result.Translated[0]);
    }

    [Fact]
    public async Task AMarkdownTextThatLosesItsMarksIsAskedAgain()
    {
        var markdown = "This is the page of the ship and it is in [the harbour](https://a.example/x) with all of the men that were on it, and that is the end of the text.\n";
        var model = new Model { Answer = (n, sent) => "[1] Esta es la página del barco, que está en [el puerto]" + (n == 1 ? "" : "⟦0⟧") + " con todos los hombres." };
        var outcome = await DocumentTranslator.TranslateAsync(model, "m", null, 0.3, DocumentKind.Markdown, markdown, CancellationToken.None);
        Assert.Equal(0, outcome.Untranslated);
        Assert.Contains("[el puerto](https://a.example/x)", outcome.Text);
    }

    [Fact]
    public void NumberedAnswersAreReadWithTheirAccidents()
    {
        var read = FeedTranslationPrompt.ParseNumbered("<think>[1] uno</think>\n```\n[1] Dijo \"hola\" y\nse fue\n[1] nota\n\n[3] tres [2]\n[2012] un año\n```", 3);
        Assert.Equal(new Dictionary<int, string> { [0] = "Dijo \"hola\" y se fue [1] nota", [2] = "tres [2] [2012] un año" }, read);
    }

    [Fact]
    public async Task APromptOfTheUserThatAsksForJsonGetsJsonAndTheOldDefaultIsNotOne()
    {
        var json = new Model();
        json.Answer = (_, _) => JsonSerializer.Serialize(JsonSerializer.Deserialize<string[]>(json.Prompts[^1].Split("TEXTOS: ")[1]).Select(Spanish));
        var text = Book(3);
        Assert.Equal(text.Select(Spanish), (await Run(json, text, "Devuelve un array JSON con {n} textos. TEXTOS: {segmentos}")).Translated);
        Assert.DoesNotContain("lista numerada", json.Systems[0]);

        var plain = new Model();
        Assert.Equal(text.Select(Spanish), (await Run(plain, text, "Traduce con gracia del {idioma}.")).Translated);
        Assert.Contains("lista numerada", plain.Systems[0]);

        Assert.Null(FeedTranslationPrompt.Custom(FeedTranslationPrompt.Default.Replace("\r\n", "\n")));
        Assert.Null(FeedTranslationPrompt.Custom(FeedTranslationPrompt.OldDefault));
        Assert.NotNull(FeedTranslationPrompt.Custom("otro"));
    }

    [Fact]
    public async Task ABadAnswerDoesNotAskForTheDefaultModelButAServerThatIsOffDoes()
    {
        var asked = 0;
        var cloud = new Model();
        var local = new Model { Answer = (n, sent) => n == 1 ? throw new LlmException("se cortó") { AnswerProblem = true } : null };
        var client = new FallbackLlmClient(local, "local", cloud, "nube", _ => { asked++; return Task.FromResult(true); });
        Assert.Null((await Run(client, Book(300))).Failure);
        Assert.Equal(0, asked);
        Assert.Empty(cloud.Requests);

        local.Answer = (_, _) => throw new LlmException("No se pudo conectar");
        Assert.True((await Run(client, Book(300))).UsedFallback);
        Assert.Equal(1, asked);
    }
}
