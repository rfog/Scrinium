using Scrinium.Ai;
using Scrinium.Core;
using Xunit;

public class AiTests
{
    sealed class Fake : ILlmClient
    {
        readonly Func<string, string> _answer;
        public int Calls;
        public string LastModel = "";
        public Fake(string name, Func<string, string> answer) { DisplayName = name; _answer = answer; }
        public string DisplayName { get; }
        public int MaxInputChars => 1000;
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(new[] { "m" });
        public Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls); LastModel = model;
            return Task.FromResult(_answer(model));
        }
    }

    static Fake Broken(string name = "roto") => new Fake(name, _ => throw new LlmException("sin conexión"));

    [Fact]
    public async Task AFailingTaskModelFallsBackToTheDefaultOnceAndStaysThere()
    {
        var primary = Broken("tarea");
        var fallback = new Fake("defecto", model => "respuesta de " + model);
        var client = new FallbackLlmClient(primary, "pequeño", fallback, "grande");

        Assert.Equal("pequeño", client.ActiveModel);
        Assert.Equal("respuesta de grande", await client.CompleteAsync("s", "p", "ignorado", 0.3, CancellationToken.None));
        Assert.True(client.UsedFallback);
        Assert.Equal("grande", client.ActiveModel);
        Assert.Equal("defecto", client.DisplayName);

        await client.CompleteAsync("s", "p", "x", 0.3, CancellationToken.None);
        Assert.Equal(1, primary.Calls); // it is not tried again in this run
        Assert.Equal("grande", LlmModels.Used(client, "pequeño"));
    }

    [Fact]
    public async Task SayingNoSendsNothingToTheDefaultModel()
    {
        var fallback = new Fake("defecto", _ => "no debería");
        var asked = 0;
        var client = new FallbackLlmClient(Broken(), "pequeño", fallback, "grande", message => { asked++; return Task.FromResult(false); });

        await Assert.ThrowsAsync<LlmException>(() => client.CompleteAsync("s", "p", "x", 0.3, CancellationToken.None));
        Assert.Equal(0, fallback.Calls);
        Assert.False(client.UsedFallback);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task SimultaneousRequestsShareTheOneQuestion()
    {
        var fallback = new Fake("defecto", model => model);
        var asked = 0;
        var gate = new TaskCompletionSource<bool>();
        var client = new FallbackLlmClient(Broken(), "pequeño", fallback, "grande", message => { Interlocked.Increment(ref asked); return gate.Task; });

        var first = client.CompleteAsync("s", "p", "x", 0.3, CancellationToken.None);
        var second = client.CompleteAsync("s", "p", "x", 0.3, CancellationToken.None);
        gate.SetResult(true);
        await Task.WhenAll(first, second);

        Assert.Equal(1, asked);
        Assert.Equal(2, fallback.Calls);
    }

    static AiSettings Lm(string model = "gemma") => new AiSettings { Provider = LlmClientFactory.LmStudio, LmStudioUrl = "http://localhost:1234/v1", LmStudioModel = model };

    [Fact]
    public void WithoutAModelThereIsNoClientAndTheProblemSaysSo()
    {
        var problems = new List<string>();
        var (client, model) = AiClientFactory.Create(Lm(""), _ => "", problems, "summary", null);
        Assert.Contains("No hay modelo", problems.Single());
    }

    [Fact]
    public void ATaskWithoutItsOwnModelUsesTheDefault()
    {
        var problems = new List<string>();
        var (client, model) = AiClientFactory.Create(Lm(), _ => "", problems, "summary", null);
        Assert.NotNull(client);
        Assert.Equal("gemma", model);
        Assert.IsNotType<FallbackLlmClient>(client);
        Assert.Empty(problems);
    }

    [Fact]
    public void ATaskModelOfAnotherProviderGetsTheDefaultBehindIt()
    {
        var ai = Lm();
        ai.TaskModels["translate"] = AiModels.Spec(LlmClientFactory.LmStudio, "otro");
        var (client, model) = AiClientFactory.Create(ai, _ => "", new List<string>(), "translate", null);
        Assert.Equal("otro", model);
        var active = Assert.IsType<FallbackLlmClient>(client);
        Assert.Equal("otro", active.ActiveModel);
    }

    [Fact]
    public void ATaskModelWhoseKeyIsMissingFallsBackToTheDefaultRightAway()
    {
        var ai = Lm();
        ai.TaskModels["ask"] = AiModels.Spec(LlmClientFactory.Claude, "claude-x");
        var (client, model) = AiClientFactory.Create(ai, _ => "", new List<string>(), "ask", null);
        Assert.Equal("gemma", model);
        Assert.IsNotType<FallbackLlmClient>(client);
    }

    [Fact]
    public void ALocalTaskModelWorksWithoutTheKeyOfTheDefault()
    {
        // A server that has LM Studio for its tasks and no Gemini key: the task runs, with nothing behind it
        var ai = new AiSettings { Provider = LlmClientFactory.Gemini, GeminiModel = "gemini-2.5-flash", LmStudioUrl = "http://127.0.0.1:1/v1" };
        ai.TaskModels["summary"] = AiModels.Spec(LlmClientFactory.LmStudio, "gemma");
        var problems = new List<string>();
        var (client, model) = AiClientFactory.Create(ai, _ => "", problems, "summary", null);
        Assert.Equal("gemma", model);
        Assert.IsNotType<FallbackLlmClient>(client);
        Assert.Empty(problems);
    }

    [Fact]
    public void ALocalTaskModelHasTheCloudDefaultBehindItWhenItsKeyIsThere()
    {
        var ai = new AiSettings { Provider = LlmClientFactory.Gemini, GeminiModel = "gemini-2.5-flash", LmStudioUrl = "http://127.0.0.1:1/v1", AskBeforeFallback = false };
        ai.TaskModels["summary"] = AiModels.Spec(LlmClientFactory.LmStudio, "gemma");
        var (client, _) = AiClientFactory.Create(ai, provider => provider == LlmClientFactory.Gemini ? "clave" : "", new List<string>(), "summary", _ => throw new InvalidOperationException("no debe preguntar"));
        Assert.Equal("gemma", Assert.IsType<FallbackLlmClient>(client).ActiveModel);
    }

    [Fact]
    public void WithNeitherUsableTheProblemOfTheDefaultIsReported()
    {
        var ai = new AiSettings { Provider = LlmClientFactory.Gemini, GeminiModel = "gemini-2.5-flash" };
        ai.TaskModels["ask"] = AiModels.Spec(LlmClientFactory.Claude, "claude-x");
        var problems = new List<string>();
        var (client, _) = AiClientFactory.Create(ai, _ => "", problems, "ask", null);
        Assert.Null(client);
        Assert.Contains("Gemini", problems.Single());
    }

    [Fact]
    public void TheSameModelAsTheDefaultNeedsNoFallback()
    {
        var ai = Lm();
        ai.TaskModels["summary"] = AiModels.Spec(LlmClientFactory.LmStudio, "gemma");
        var (client, _) = AiClientFactory.Create(ai, _ => "", new List<string>(), "summary", null);
        Assert.IsNotType<FallbackLlmClient>(client);
    }

    [Fact]
    public void ModelSpecsParseAndLabel()
    {
        Assert.True(AiModels.TryParse("Claude|claude-sonnet", out var provider, out var model));
        Assert.Equal(("Claude", "claude-sonnet"), (provider, model));
        Assert.False(AiModels.TryParse("Desconocido|x", out _, out _));
        Assert.False(AiModels.TryParse("sinbarra", out _, out _));
        Assert.Equal("Claude · claude-sonnet", AiModels.Label("Claude|claude-sonnet"));
    }
}
