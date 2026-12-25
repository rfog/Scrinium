using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Scrinium.Core;
using Scrinium.Core.Platform;
using Scrinium.Core.Projects;
using Scrinium.Remote;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Server;
using Scrinium.Server.Semantic;
using Xunit;

namespace Scrinium.Tests;

/// <summary>The «Documentalista» by meaning: an app and a server with their own indexes of the same bases, over HTTP, with a stand-in for the model.</summary>
[Collection("server")]
public sealed class ProjectMeaningTests : IDisposable
{
    const string Password = "una contraseña larga";
    readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "scrinium-meaning-" + Guid.NewGuid().ToString("N"))).FullName;
    readonly string _inbox, _cloud;
    readonly List<IndexDefinition> _definitions = new();
    readonly IndexCatalog _catalog;
    readonly ProjectPlaces _places;
    readonly int _port;
    WebServer _web;

    public ProjectMeaningTests()
    {
        _inbox = Directory.CreateDirectory(Path.Combine(_root, "Inbox")).FullName;
        _cloud = Directory.CreateDirectory(Path.Combine(_root, "nube")).FullName;
        _places = new ProjectPlaces(new Dictionary<string, string> { ["Nube"] = _cloud }, _inbox);
        _definitions.Add(new IndexDefinition { Name = "Inbox", BaseRoot = _inbox, PortableId = "{Inbox}" });
        foreach (var name in new[] { "Viajes", "Cocina", "Actas" })
            _definitions.Add(new IndexDefinition { Name = name, BaseRoot = Directory.CreateDirectory(Path.Combine(_cloud, name)).FullName, PortableId = "{Nube}/" + name });
        _catalog = new IndexCatalog(() => _definitions, () => Path.Combine(_root, "indexes"), new FolderIndexer(ExtractorRegistry.CreateDefault()), ExtractorRegistry.CreateDefault(), () => _inbox);
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
    }

    public void Dispose()
    {
        _web?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>The stand-in: only what the text says of the sea or of eating, whatever the words. A text of neither points elsewhere.</summary>
    static float[] Vector(string text)
    {
        var vector = new float[E5Embedder.Dimensions];
        var folded = AskService.Fold(text);
        int Of(params string[] words) => words.Sum(w => folded.Split(w).Length - 1);
        vector[0] = Of("mar", "buque", "travesia", "navegar", "barco");
        vector[1] = Of("cocina", "guiso", "horno");
        vector[2] = 0.3f;
        var norm = (float)Math.Sqrt(vector.Sum(v => v * v));
        return vector.Select(v => v / norm).ToArray();
    }

    /// <param name="chosen">The bases the server has by meaning.</param>
    async Task ServeAsync(bool inbox = true, params string[] chosen)
    {
        foreach (var d in _definitions) await _catalog.UpdateAsync(d, false, null, CancellationToken.None);
        var data = Directory.CreateDirectory(Path.Combine(_root, "server")).FullName;
        PlatformServices.Paths = new ServerPaths(data);
        PlatformServices.Secrets = new FileSecretStore(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new
        {
            InboxFolder = _inbox, Roots = new { Nube = _cloud }, Bases = new[] { "{Nube}/Viajes", "{Nube}/Cocina", "{Nube}/Actas" }, Web = new { Enabled = true, AllowInbox = inbox },
        }));
        var context = new ServerContext(data);
        foreach (var d in context.Catalog.Definitions()) await context.Catalog.UpdateAsync(d, false, null, CancellationToken.None);
        File.WriteAllText(context.PasswordFile, PasswordHasher.Hash(Password));
        context.Semantic.PassageVectors = texts => texts.Select(Vector).ToArray();
        context.Semantic.QueryVector = Vector;
        context.Semantic.Bases = chosen;
        context.Semantic.Pass(default);
        _web = new WebServer(new ServerBackend(context, null));
        _web.Start(false, _port, null);
    }

    MeaningServer Ask(string password = Password) => MeaningServer.For("http://127.0.0.1:" + _port, () => password);

    async Task<(ProjectFindings Findings, MeaningServer Server)> FindAsync(Project project, string password = Password)
    {
        using var server = Ask(password);
        return (await ProjectFinder.FindAsync(_catalog, ProjectFinder.Scope(project, _places, _definitions, _catalog.MetadataFor, new List<string>()), project, _places, null, CancellationToken.None, server.AskAsync), server);
    }

    Project Voyage(params string[] bases)
    {
        var project = Project.Create(Path.Combine(_inbox, "Proyectos", "Uno"));
        project.Subject = new List<string> { "Verne" };
        project.Topics = new List<ProjectTopic> { new() { Title = "La travesía en barco", Terms = new List<string> { "yate" } } };
        project.Bases = bases.ToList();
        return project;
    }

    static string Names(ProjectFindings findings) => string.Join(" ", findings.Topics.Single().Hits.Select(h => h.FileName));

    [Fact]
    public async Task WhatIsSaidWithOtherWordsComesOutToo()
    {
        Write("Inbox/Proyectos/Uno/Uno.md", "Mi borrador sobre la travesía de Verne en barco por el mar.");
        Write("nube/Viajes/palabras.txt", "Verne compró un yate para navegar por el mar.");
        Write("nube/Viajes/otras.txt", "El escritor de Nantes salió en su buque a navegar por el mar.");
        Write("nube/Viajes/copia/otras.txt", "El escritor de Nantes salió en su buque a navegar por el mar.");
        Write("nube/Viajes/guiso.txt", "Un guiso de cocina al horno.");
        Write("nube/Cocina/mar.txt", "Navegar por el mar en barco, de otra base.");
        await ServeAsync(true, "Viajes", "Cocina");

        var (found, _) = await FindAsync(Voyage("{Nube}/Viajes"));
        Assert.Equal("palabras.txt otras.txt", Names(found)); // both ways first; the draft, the cooking and the other base do not come
        var hit = found.Topics[0].Hits[1];
        Assert.True(hit.ByMeaning);
        Assert.Contains("Nantes", hit.Passage);
        Assert.Single(hit.Copies);
        Assert.False(found.Topics[0].Hits[0].ByMeaning);
        Assert.DoesNotContain(found.Warnings, w => w.Contains("Solo por palabras") || w.Contains("solo por el nombre"));

        // It is kept, and what is discarded does not come back, nor its copies
        var project = Voyage("{Nube}/Viajes");
        ProjectResults.Save(project.Folder, found, found.Warnings, _places);
        Assert.True(ProjectResults.Load(project, _places)!.Value.Findings.Topics[0].Hits[1].ByMeaning);
        project.Discarded = hit.Copies.Prepend(hit.FullPath).Select(_places.Name).ToList();
        Assert.Equal("palabras.txt", Names((await FindAsync(project)).Findings));
    }

    [Fact]
    public async Task OnlyWhatIsNewSinceTheLastReportComesOutByWordsAndByMeaning()
    {
        var since = DateTimeOffset.Now.AddDays(-2);
        void Old(string path) { File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-9)); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-9)); }
        for (var i = 0; i < 60; i++) Old(Write("nube/Viajes/viejo" + i + ".txt", "Verne compró un yate para navegar por el mar en barco, travesía " + i + "."));
        // Made long ago and copied today: its own date is the old one
        File.SetLastWriteTimeUtc(Write("nube/Viajes/sub/copiado.txt", "Un yate de Verne, y nada más que decir de otras cosas."), DateTime.UtcNow.AddYears(-9));
        Write("nube/Viajes/sentido.txt", "El escritor de Nantes salió en su buque a navegar por el mar.");
        Write("nube/Viajes/guardado.txt", "Verne tenía otro yate, el Saint-Michel, en el mar.");
        Write("nube/Cocina/otra.txt", "Verne y su yate, en una base no elegida.");
        await ServeAsync(true, "Viajes", "Cocina");
        var project = Voyage("{Nube}/Viajes");
        project.Sources.Add(new ProjectSource { Path = "{Nube}/Viajes/guardado.txt" });

        async Task<ProjectFindings> News(DateTimeOffset from, bool meaning)
        {
            using var server = Ask();
            return await ProjectFinder.FindAsync(_catalog, ProjectFinder.Scope(project, _places, _definitions, _catalog.MetadataFor, new List<string>()), project, _places, null, CancellationToken.None, meaning ? server.AskAsync : null, from);
        }
        var found = await News(since, true);
        // .NET does not read the date a file was made on Linux (it gives the oldest of the other two), so an old file copied today is not seen as new there
        var copied = OperatingSystem.IsLinux() ? 0 : 1;
        Assert.Equal(new[] { "copiado.txt", "sentido.txt" }.Skip(1 - copied), found.Topics.Single().Hits.Select(h => h.FileName).Order());
        Assert.Equal(2 + copied, found.NewFiles);
        Assert.Equal(copied == 1 ? "copiado.txt" : "", Names(await News(since, false)));
        Assert.Equal(20, (await FindAsync(project)).Findings.Topics.Single().Hits.Count(h => !h.ByMeaning)); // without it, everything, as always

        var nothing = await News(DateTimeOffset.Now.AddHours(1), true);
        Assert.True(nothing.NewFiles == 0 && nothing.Topics.Count == 0);

        ProjectResults.Save(project.Folder, found, found.Warnings, _places);
        Assert.Equal(since, ProjectResults.Load(project, _places)!.Value.Findings.Since);
    }

    /// <summary>A big base goes in slices: what arrives meanwhile does not wait for it to finish.</summary>
    [Fact]
    public void WhatArrivesDoesNotWaitForABigBase()
    {
        for (var i = 0; i < 6; i++) Write("nube/Viajes/v" + i + ".txt", "El buque " + i + " cruza el mar.");
        Write("nube/Cocina/uno.txt", "Un guiso de cocina.");
        var data = Directory.CreateDirectory(Path.Combine(_root, "server")).FullName;
        PlatformServices.Paths = new ServerPaths(data);
        File.WriteAllText(Path.Combine(data, "machine.json"), JsonSerializer.Serialize(new { InboxFolder = _inbox, Roots = new { Nube = _cloud }, Bases = new[] { "{Nube}/Viajes", "{Nube}/Cocina" } }));
        var context = new ServerContext(data);
        void Index() { foreach (var d in context.Catalog.Definitions()) context.Catalog.UpdateAsync(d, false, null, CancellationToken.None).GetAwaiter().GetResult(); }
        Index();
        var read = new List<string>();
        context.Semantic.PassageVectors = texts => { read.AddRange(texts); return texts.Select(Vector).ToArray(); };
        context.Semantic.QueryVector = Vector;
        context.Semantic.Bases = new[] { "Viajes", "Cocina" };
        var slice = SemanticService.Slice;
        try
        {
            SemanticService.Slice = TimeSpan.Zero;
            context.Semantic.Pass(default);
            Assert.Contains("guiso", Assert.Single(read)); // the smaller base first
            context.Semantic.Pass(default);
            Write("Inbox/recien.txt", "Un barco recién llegado.");
            Index();
            context.Semantic.Pass(default);
            Assert.Contains("recién", read[2]);
        }
        finally { SemanticService.Slice = slice; }
        context.Semantic.Pass(default);
        Assert.Equal(8, read.Count);
        Assert.Equal(8, context.Semantic.Store.Counts().Sources);
    }

    [Fact]
    public async Task ABigBaseNobodyAskedForDoesNotTakeThePlaces()
    {
        for (var i = 0; i < 80; i++) Write("nube/Cocina/" + i + ".txt", "Navegar por el mar en barco, travesía " + i + ".");
        Write("nube/Viajes/largo.txt", string.Join("\n\n", Enumerable.Range(0, 60).Select(i => "Capítulo " + i + ": el buque sale a navegar por el mar. " + new string('x', 900))));
        Write("nube/Viajes/otro.txt", "El buque cruza el mar.");
        await ServeAsync(true, "Viajes", "Cocina");
        using var server = Ask();
        var answer = await server.AskAsync(new MeaningQuestion { Queries = { "travesía en barco" }, Bases = { "{Nube}/Viajes" }, Max = 5 }, CancellationToken.None);
        Assert.Equal(new[] { "{Nube}/Viajes/largo.txt", "{Nube}/Viajes/otro.txt" }, answer.Found.Single().Select(h => h.Path).Order());
        Assert.Equal(new[] { "{Nube}/Viajes" }, answer.Covered);
    }

    [Fact]
    public async Task ABaseTheServerDoesNotHaveByMeaningIsSaid()
    {
        Write("nube/Viajes/palabras.txt", "Verne compró un yate para navegar.");
        Write("nube/Actas/buque.txt", "El buque salió a navegar por el mar.");
        await ServeAsync(true, "Viajes");
        var (found, _) = await FindAsync(Voyage("{Nube}/Viajes", "{Nube}/Actas"));
        Assert.Equal("palabras.txt", Names(found));
        Assert.Contains(found.Warnings, w => w.StartsWith("Solo por palabras") && w.EndsWith(": Actas."));
    }

    [Theory]
    [InlineData(true, "otra", "ontraseña")]
    [InlineData(false, Password, "desactivado el Inbox")]
    public async Task WithoutTheServerItGoesOnByWordsAndSaysWhy(bool inbox, string password, string reason)
    {
        Write("nube/Viajes/palabras.txt", "Verne compró un yate para navegar.");
        await ServeAsync(inbox, "Viajes");
        var (found, server) = await FindAsync(Voyage("{Nube}/Viajes"), password);
        Assert.Equal("palabras.txt", Names(found));
        Assert.Contains(reason, server.Problem);
        _web.Dispose();
        _web = null;
        (found, server) = await FindAsync(Voyage("{Nube}/Viajes"));
        Assert.Equal("palabras.txt", Names(found));
        Assert.Contains("no responde", server.Problem);
    }

    [Fact]
    public async Task ByMeaningTooWhatIsCentralHasEveryIdea()
    {
        Write("nube/Viajes/ambas.txt", "Verne navegó por el mar de España en su buque.");
        Write("nube/Viajes/solo-verne.txt", "Verne salió en su buque a navegar por el mar.");
        Write("nube/Viajes/nadie.txt", "El buque salió a navegar por el mar en barco.");
        await ServeAsync(true, "Viajes");
        var project = Voyage("{Nube}/Viajes");
        project.Ideas = ProjectTopics.IdeasIn("Verne\nEspaña");
        project.Instructions = "Las travesías en barco de Verne por España";
        var (found, server) = await FindAsync(project);
        Assert.Null(server.Problem);
        Assert.Equal("ambas.txt", string.Join(" ", found.Topics[0].Hits.Select(h => h.FileName)));
        var topic = Assert.Single(found.Topics[1].Hits);
        Assert.Equal("solo-verne.txt", topic.FileName);
        Assert.True(topic.ByMeaning);
    }

    [Fact]
    public async Task TheAppChoosesTheBasesAndNotOnesThatDoNotFit()
    {
        Write("nube/Viajes/a.txt", "El buque cruza el mar.");
        Write("nube/Cocina/b.txt", "Un guiso de cocina al horno.");
        await ServeAsync(true, "Viajes");
        using var server = Ask();
        var setup = await server.SetupAsync(CancellationToken.None);
        Assert.Equal(new[] { "Viajes" }, setup.Status.Bases);
        Assert.True(setup.Status.Inbox);
        var voyages = setup.Available.Single(b => b.Name == "Viajes");
        Assert.True(voyages.Chosen && voyages.Indexed && !voyages.TooBig && voyages.Done == 1 && voyages.Documents == 1 && voyages.Passages > 0);
        Assert.False(setup.Available.Single(b => b.Name == "Cocina").Chosen);

        Assert.True(await server.SaveSetupAsync(new[] { "Viajes", "Cocina" }, false, CancellationToken.None));
        setup = await server.SetupAsync(CancellationToken.None);
        Assert.Equal(new[] { "Viajes", "Cocina" }, setup.Status.Bases);
        Assert.False(setup.Status.Inbox);

        var most = SemanticService.MaxPassages;
        try
        {
            SemanticService.MaxPassages = 1;
            Assert.True(await server.SaveSetupAsync(new[] { "Viajes" }, true, CancellationToken.None)); // leaving out is always possible
            Assert.False(await server.SaveSetupAsync(new[] { "Viajes", "Cocina" }, true, CancellationToken.None));
            Assert.Contains("Cocina", server.Problem);
            Assert.Equal(new[] { "Viajes" }, (await server.SetupAsync(CancellationToken.None)).Status.Bases);
        }
        finally { SemanticService.MaxPassages = most; }
        await server.LeaveAsync();

        using var wrong = Ask("otra");
        Assert.Null(await wrong.SetupAsync(CancellationToken.None));
        Assert.Contains("ontraseña", wrong.Problem);
    }

    [Fact]
    public async Task ItNeedsASession()
    {
        await ServeAsync(true, "Viajes");
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("X-Anaquel", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("http://127.0.0.1:" + _port + MeaningQuestion.Path, new StringContent("{}"))).StatusCode);
    }
}
