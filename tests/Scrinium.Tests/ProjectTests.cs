using Scrinium.Ai;
using Scrinium.Core;
using Scrinium.Core.Projects;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Xunit;

namespace Scrinium.Tests;

/// <summary>Projects and the first part of their «Documentalista»: what is looked for, where, and what must not come out.</summary>
public sealed class ProjectTests : IDisposable
{
    readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "scrinium-project-" + Guid.NewGuid().ToString("N"))).FullName;
    readonly string _inbox, _cloud;
    readonly List<IndexDefinition> _definitions = new();
    readonly IndexCatalog _catalog;
    readonly ProjectPlaces _places;

    public ProjectTests()
    {
        _inbox = Directory.CreateDirectory(Path.Combine(_root, "Inbox")).FullName;
        _cloud = Directory.CreateDirectory(Path.Combine(_root, "nube")).FullName;
        _places = new ProjectPlaces(new Dictionary<string, string> { ["Nube"] = _cloud }, _inbox);
        _definitions.Add(new IndexDefinition { Name = "Inbox", BaseRoot = _inbox, PortableId = "{Inbox}" });
        _catalog = new IndexCatalog(() => _definitions, () => Path.Combine(_root, "indexes"), new FolderIndexer(ExtractorRegistry.CreateDefault()), ExtractorRegistry.CreateDefault(), () => _inbox);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    void AddBase(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_cloud, name)).FullName;
        _definitions.Add(new IndexDefinition { Name = name, BaseRoot = folder, PortableId = "{Nube}/" + name });
    }

    string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    async Task IndexAsync() { foreach (var d in _definitions) await _catalog.UpdateAsync(d, false, null, CancellationToken.None); }

    async Task<ProjectFindings> FindAsync(Project project, List<string> warnings = null) =>
        await ProjectFinder.FindAsync(_catalog, ProjectFinder.Scope(project, _places, _definitions, _catalog.MetadataFor, warnings ?? new List<string>()), project, _places, null, CancellationToken.None);

    static ProjectTopic Topic(string title, params string[] terms) => new() { Title = title, Terms = terms.ToList() };

    sealed class FakeModel : ILlmClient
    {
        readonly Queue<string> _answers;
        public readonly List<string> Prompts = new();
        public FakeModel(int maxChars, params string[] answers) { MaxInputChars = maxChars; _answers = new Queue<string>(answers); }
        public string DisplayName => "simulado";
        public int MaxInputChars { get; }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(new[] { "m" });
        public Action<int> OnCall;
        public Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Prompts.Add(prompt);
            OnCall?.Invoke(Prompts.Count);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_answers.Count > 1 ? _answers.Dequeue() : _answers.Peek());
        }
    }

    [Fact]
    public void TheFileKeepsWhatThisVersionOrThisComputerDoesNotKnow()
    {
        var folder = Path.Combine(_inbox, "Proyectos", "Uno");
        Write("Inbox/Proyectos/Uno/scrinium-proyecto.json", """
            {"version":3,"name":"Uno","bases":["{Otro}/Historia"],"topics":[{"title":"T","terms":["a1"],"enabled":false,"peso":7}],
             "discarded":["{Otro}/x.pdf"],"lastRun":{"at":"2026-12-20T18:30:00Z","documents":["{Nube}/a.pdf"]}}
            """);
        var project = Project.Load(folder);
        Assert.False(project.ChangedOutside());
        project.Instructions = "fechas";
        project.Save();
        var text = File.ReadAllText(project.FilePath);
        foreach (var kept in new[] { "{Otro}/Historia", "{Otro}/x.pdf", "\"peso\": 7", "lastRun", "{Nube}/a.pdf", "\"version\": 3", "fechas" }) Assert.Contains(kept, text);
        Assert.False(Project.Load(folder).Topics[0].Enabled);
        Assert.False(project.ChangedOutside());

        File.WriteAllText(project.FilePath, text.Replace("fechas", "cifras"));
        Assert.True(project.ChangedOutside());
        File.WriteAllText(project.FilePath, "{ roto");
        Assert.Throws<InvalidDataException>(() => Project.Load(folder));
        Assert.Equal("{ roto", File.ReadAllText(project.FilePath)); // a damaged file is not replaced by an empty project
    }

    [Fact]
    public async Task ReportsAndTheProjectFileAreNotIndexedButTheRestIs()
    {
        Project.Create(Path.Combine(_inbox, "Proyectos", "Uno"));
        Write("Inbox/Proyectos/Uno/Uno.md", "palabrota borrador");
        Write("Inbox/Proyectos/Uno/Material/m.txt", "palabrota material");
        var report = Write("Inbox/Proyectos/Uno/Informes/2026.md", "palabrota informe");
        Write("Inbox/Proyectos/Uno/scrinium-proyecto (conflicto).json", "palabrota conflicto");
        Write("Inbox/Informes/otro.txt", "palabrota de una carpeta cualquiera");
        await IndexAsync();
        async Task<string> Found() => string.Join(" ", (await _catalog.SearchAsync(_catalog.Targets(_definitions), "palabrota", 20, CancellationToken.None)).Hits.Select(h => h.FileName).Order(StringComparer.Ordinal));
        Assert.Equal("Uno.md m.txt otro.txt", await Found());

        // Nor in the pass over the folder of a report just written
        await _catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(report, report) }, false);
        Assert.Equal("Uno.md m.txt otro.txt", await Found());

        // A folder that becomes a project with its reports already indexed: they go
        Write("Inbox/Dos/Informes/viejo.md", "palabrota vieja");
        await IndexAsync();
        Assert.Contains("viejo.md", await Found());
        Project.Create(Path.Combine(_inbox, "Dos"));
        await IndexAsync();
        Assert.Equal("Uno.md m.txt otro.txt", await Found());
    }

    [Fact]
    public async Task WhatComesOutIsFromTheChosenBasesAndNotFromTheProjectItself()
    {
        AddBase("Bebidas"); AddBase("Historia"); AddBase("SinIndice");
        var project = Project.Create(Path.Combine(_inbox, "Proyectos", "Ginebra"));
        Write("Inbox/Proyectos/Ginebra/Ginebra.md", "La ginebra holandesa, jenever, de Schiedam.");
        Write("Inbox/Proyectos/Ginebra/Informes/viejo.md", "jenever jenever");
        Write("Inbox/suelto.txt", "Una nota sobre la jenever.");
        Write("nube/Bebidas/genever.txt", "Genever is the juniper spirit of the Low Countries.");
        Write("nube/Bebidas/suiza.txt", "Geneva is a city on a lake. Genève est une ville.");
        Write("nube/Bebidas/catalogo.txt", "jenever, precio 12");
        Write("nube/Historia/no elegida.txt", "jenever en la historia");
        _definitions.RemoveAll(d => d.Name == "SinIndice");
        await IndexAsync();
        AddBase("SinIndice");

        project.Topics.Add(Topic("Ginebra holandesa", "jenever", "genever"));
        project.Topics.Add(Topic("Sin marcar", "city"));
        project.Topics[1].Enabled = false;
        project.Topics.Add(Topic("Sin palabras"));
        project.Bases = new List<string> { "{Inbox}", "{Nube}/Bebidas", "{Nube}/SinIndice", "{Otro}/Lejos" };
        project.Discarded.Add(_places.Name(Path.Combine(_cloud, "Bebidas", "catalogo.txt")));
        Assert.Equal("{Nube}/Bebidas/catalogo.txt", project.Discarded[0]);

        var warnings = new List<string>();
        var findings = await FindAsync(project, warnings);
        Assert.Equal(new[] { "Ginebra holandesa", "Sin palabras" }, findings.Topics.Select(t => t.Topic.Title));
        // The text in English is there although the draft is in Spanish; Geneva, which starts the same, is not
        Assert.Equal(new[] { "genever.txt", "suelto.txt" }, findings.Topics[0].Hits.Select(h => h.FileName).Order(StringComparer.Ordinal));
        Assert.Empty(findings.Topics[1].Hits);
        Assert.Contains(warnings, w => w.Contains("{Otro}/Lejos"));
        Assert.Contains(warnings, w => w.Contains("SinIndice"));

        project.Bases.Clear(); // everywhere
        Assert.Contains("no elegida.txt", (await FindAsync(project)).Topics[0].Hits.Select(h => h.FileName));
    }

    [Fact]
    public async Task TheDocumentWithTheTermsTogetherGoesFirstWithThatPassage()
    {
        AddBase("Docs");
        var filler = string.Join("\n\n", Enumerable.Range(0, 60).Select(i => "Relleno número " + i + " que no habla de nada en particular y ocupa sitio en la página."));
        Write("nube/Docs/enciclopedia.txt", "molinos\n\n" + filler + "\n\nSchiedam\n\n" + filler + "\n\naspas");
        Write("nube/Docs/articulo.txt", filler + "\n\nLos molinos de Schiedam tienen las aspas muy altas.\n\n" + filler);
        for (var i = 0; i < 6; i++) Write("nube/Docs/molino " + i + ".txt", "Un molino cualquiera. " + filler);
        await IndexAsync();
        var project = Project.Create(Path.Combine(_inbox, "Proyectos", "P"));
        project.Topics.Add(Topic("Molinos", "molino", "Schiedam", "aspas"));
        var hits = (await FindAsync(project)).Topics[0].Hits;
        Assert.Equal("articulo.txt", hits[0].FileName);
        Assert.Contains("tienen las aspas muy altas", hits[0].Passage);
        Assert.Equal("molino", hits[0].Terms.Last()); // the one every document has tells the least
        Assert.Contains(("molinos", true), new TermSet(hits[0].Terms).Mark("Los molinos de Schiedam"));
        Assert.Equal("Cañón 😀 a molino", string.Concat(new TermSet(new[] { "molino" }).Mark("Cañón 😀 a molino").Select(p => p.Text)));
    }

    static string Filler(int paragraphs) => string.Join("\n\n", Enumerable.Range(0, paragraphs).Select(i => "Relleno número " + i + " que no habla de nada en particular y ocupa sitio en la página."));

    [Fact]
    public async Task ADocumentHasToTalkAboutTheSubjectNearTheTopic()
    {
        AddBase("Docs"); AddBase("Otra");
        Write("nube/Docs/historia.txt", "En el siglo XIX la jenever de Schiedam se vendía en medio mundo. " + Filler(40));
        Write("nube/Docs/siglo.txt", "La novela del siglo XIX. " + Filler(5));
        Write("nube/Docs/lejos.txt", "La literatura del siglo XIX.\n\n" + Filler(120) + "\n\nBebieron una jenever.");
        Write("nube/Otra/copia con otro nombre.txt", File.ReadAllText(Path.Combine(_cloud, "Docs", "historia.txt")));
        var draft = "Mi borrador sobre la jenever del siglo XIX en Schiedam, con sus destilerías. " + Filler(5);
        Write("Inbox/Proyectos/P/P.md", draft);
        Write("Inbox/suelto/P.md", draft);
        await IndexAsync();
        var project = Project.Create(Path.Combine(_inbox, "Proyectos", "P"));
        project.Topics.Add(Topic("Historia", "siglo XIX", "Nolet"));
        Assert.Contains("siglo.txt", (await FindAsync(project)).Topics[0].Hits.Select(h => h.FileName));
        Assert.Contains((await FindAsync(project)).Warnings, w => w.Contains("asunto"));

        project.Subject = new List<string> { "jenever", "Schiedam" };
        var findings = await FindAsync(project);
        Assert.Empty(findings.Warnings);
        var hit = Assert.Single(findings.Topics[0].Hits); // not the copy of the draft, nor the same text twice, nor the book that names it far away
        Assert.Contains("medio mundo", hit.Passage);
        Assert.Single(hit.Copies);

        // It is there the next time, without what has been discarded since, and none of it is indexed
        ProjectResults.Save(project.Folder, findings, new[] { "un aviso" }, _places);
        var back = ProjectResults.Load(project, _places)!.Value;
        Assert.Equal("Historia", back.Findings.Topics[0].Topic.Title);
        Assert.Equal(hit.FullPath, back.Findings.Topics[0].Hits[0].FullPath);
        Assert.Equal(hit.Copies, back.Findings.Topics[0].Hits[0].Copies);
        Assert.Equal("un aviso", Assert.Single(back.Findings.Warnings));
        Assert.DoesNotContain(_cloud.Replace("\\", "\\\\"), File.ReadAllText(Path.Combine(project.Folder, ProjectResults.FileName)));
        Assert.Single(ProjectText.FilesOf(project.Folder));
        project.Discarded.Add(_places.Name(hit.FullPath));
        Assert.Empty(ProjectResults.Load(project, _places)!.Value.Findings.Topics[0].Hits);
        File.WriteAllText(Path.Combine(project.Folder, ProjectResults.FileName), "{ roto");
        Assert.Null(ProjectResults.Load(project, _places));
    }

    [Fact]
    public async Task WhatHasEveryIdeaComesApartAndTheTopicsAreAboutTheMainOne()
    {
        AddBase("Todo");
        var filler = string.Join("\n\n", Enumerable.Range(0, 12).Select(i => "Relleno " + i + " " + new string('x', 900)));
        Write("nube/Todo/ambas.txt", "Verne visitó España en su yate y volvió a España.");
        Write("nube/Todo/ingles.txt", "Verne sailed along the Spanish coast in his yacht.");
        Write("nube/Todo/Vida de Verne.txt", filler + "\n\nEl escritor desembarcó en España.\n\n" + filler);
        Write("nube/Todo/lejos.txt", "Verne escribía novelas.\n\n" + filler + "\n\nUna receta de España.");
        Write("nube/Todo/solo-verne.txt", "Verne tuvo un yate en Nantes.");
        Write("nube/Todo/solo-espana.txt", "Un yate llegó a España con turistas.");
        Write("nube/Todo/creditos.txt", "Verne, La isla misteriosa. Impreso en España. ISBN 84-473-3102-4");
        await IndexAsync();
        var project = Project.Create(Path.Combine(_inbox, "Proyectos", "Uno"));
        project.Ideas = ProjectTopics.IdeasIn("Verne\n España, Spain ,Spanish\n\n");
        project.Topics = new List<ProjectTopic> { Topic("El barco", "yate", "yacht") };
        project.Save();
        project = Project.Load(project.Folder);
        Assert.Equal(new[] { "Verne", "España", "Spain", "Spanish" }, project.Words);

        var found = await FindAsync(project);
        Assert.Equal(new[] { "Lo central: Verne + España", "El barco" }, found.Topics.Select(t => t.Topic.Title));
        var central = found.Topics[0].Hits.Select(h => h.FileName).ToList();
        Assert.Equal(new[] { "Vida de Verne.txt", "ambas.txt", "creditos.txt", "ingles.txt" }, central.Order(StringComparer.Ordinal));
        Assert.Equal("ambas.txt", central[0]);
        Assert.Equal("creditos.txt", central[^1]); // every Spanish book says where it was printed
        Assert.Contains("desembarcó", found.Topics[0].Hits.Single(h => h.FileName == "Vida de Verne.txt").Passage);
        // The rest is only what is about the main idea, and does not repeat what is already above
        Assert.Equal("solo-verne.txt", string.Join(" ", found.Topics[1].Hits.Select(h => h.FileName)));

        // Without topics there is still what it is about; one idea alone is not a group
        project.Topics.Clear();
        Assert.Equal(4, Assert.Single((await FindAsync(project)).Topics).Hits.Count);
        project.Ideas.RemoveAt(1);
        Assert.Empty((await FindAsync(project)).Topics);
    }

    [Fact]
    public void TheIdeasOfTheModelAreSeveralOrNone()
    {
        const string Topics = "{\"temas\":[{\"titulo\":\"A\",\"terminos\":[\"b1\"]}]";
        Assert.Equal(new[] { "Verne", "España|Spain" }, ProjectTopics.ParseIdeas(Topics + ",\"ideas\":[[\"Verne\"],[\"España\",\"Spain\",\"españa\"],[]]}").Select(i => string.Join("|", i)));
        foreach (var none in new[] { "}", ",\"ideas\":[]}", ",\"ideas\":[[\"jenever\",\"gin\"]]}", ",\"ideas\":\"Verne\"}", ",\"ideas\":[\"Verne\",\"España\"]}" }) Assert.Empty(ProjectTopics.ParseIdeas(Topics + none));
    }

    [Fact]
    public void TheNoteOfSourcesKeepsWhatTheUserWritesInIt()
    {
        var project = Project.Create(Path.Combine(_inbox, "Proyectos", "P"));
        ProjectSource Source(string name) => new() { Path = "{Nube}/Docs/" + name, Base = "Docs", Topic = "Historia", Passage = "Uno.\r\n\r\n\r\nDos." };
        ProjectSource a = Source("a [1].txt"), b = Source("b.txt"), c = Source("c.txt");
        foreach (var s in new[] { a, b, b, c }) ProjectNote.Add(project, s, "scrinium://doc/" + s.Name[0]);
        string Text() => File.ReadAllText(ProjectNote.PathIn(project.Folder));
        Assert.StartsWith("# Fuentes de P\n\n## [a \\[1\\].txt](scrinium://doc/a)\n\n*Docs · Historia*\n\n> Uno.\n>\n> Dos.\n\n## [b.txt]", Text());
        Assert.Equal(3, Text().Split("\n## ").Length - 1);

        Assert.True(ProjectNote.Remove(project, a, "scrinium://doc/a"));
        Assert.StartsWith("# Fuentes de P\n\n## [b.txt]", Text());
        File.WriteAllText(ProjectNote.PathIn(project.Folder), Text().TrimEnd().Replace("\n", "\r\n") + "\r\n\r\nMi comentario.");
        Assert.True(ProjectNote.Remove(project, b, "scrinium://doc/b"));
        Assert.False(ProjectNote.Remove(project, c, "scrinium://doc/c")); // something was written under it
        Assert.Contains("[c.txt]", Text());
        Assert.Contains("Mi comentario.", Text());

        project.Sources.Add(c);
        project.Save();
        Assert.Equal("Historia", Project.Load(project.Folder).Sources[0].Topic);
    }

    const string TwoTopics = """
        <think>a ver {esto}</think>Aquí van:
        ```json
        {"asunto":["jenever","Schiedam","Jenever"],"temas":[{"titulo":"Vino de malta","terminos":["moutwijn","vino de malta","Moutwijn ","«malt wine»"]},{"titulo":"Vacío","terminos":[]},{"titulo":"Molinos","terminos":["windmill","molino de viento"]}]}
        ```
        """;

    [Fact]
    public async Task TheTopicsOfTheModelDoNotUndoWhatTheUserCorrected()
    {
        var folder = Path.Combine(_inbox, "Proyectos", "P");
        Project.Create(folder);
        Write("Inbox/Proyectos/P/P.md", "El borrador.");
        Write("Inbox/Proyectos/P/Informes/i.md", "NO LEER");
        var text = ProjectText.Read(_catalog, folder, CancellationToken.None);
        Assert.Equal("P.md", Assert.Single(text.Files).Name);

        var model = new FakeModel(20000, "no es JSON", TwoTopics); // it is asked once more
        var (topics, subject, _, cut) = await ProjectTopics.ProposeAsync(model, "m", text, "fechas y cifras", null, CancellationToken.None);
        Assert.False(cut);
        Assert.Equal(2, model.Prompts.Count);
        Assert.Contains("El borrador.", model.Prompts[0]);
        Assert.Equal(new[] { "jenever", "Schiedam" }, subject);
        Assert.Empty(ProjectTopics.ParseSubject("{\"temas\":[{\"titulo\":\"A\",\"terminos\":[\"b1\"]}]}"));
        Assert.Contains("fechas y cifras", model.Prompts[0]);
        Assert.DoesNotContain("NO LEER", model.Prompts[0]);
        Assert.Equal(new[] { "Vino de malta", "Molinos" }, topics.Select(t => t.Title));
        Assert.Equal(new[] { "moutwijn", "vino de malta", "malt wine" }, topics[0].Terms);

        var mine = new List<ProjectTopic> { Topic("MOLINOS", "molino negro"), Topic("Lo de la malta", "moutwijn", "vino de malta") };
        Assert.Equal(0, ProjectTopics.Merge(mine, topics));
        Assert.Equal("molino negro", Assert.Single(mine[0].Terms));
        Assert.Equal(1, ProjectTopics.Merge(mine, new[] { Topic("Exportación", "América") }));

        await Assert.ThrowsAsync<LlmException>(() => ProjectTopics.ProposeAsync(new FakeModel(20000, "nada"), "m", text, "", null, CancellationToken.None));
        Assert.Null(ProjectTopics.Parse("{\"temas\":[1,{\"titulo\":3,\"terminos\":\"x\"}]}"));
    }

    [Fact]
    public async Task ALongProjectGoesInPartsAndTheDraftIsNeverCut()
    {
        var text = new ProjectText();
        text.Files.Add(("libro.txt", string.Concat(Enumerable.Repeat("paja ", 40000))));
        text.Files.Add(("borrador.md", "PRINCIPIO " + new string('b', 3000) + " FINAL"));
        var model = new FakeModel(8000, TwoTopics);
        var (topics, _, _, cut) = await ProjectTopics.ProposeAsync(model, "m", text, "", null, CancellationToken.None);
        Assert.True(cut);
        Assert.Equal(2, topics.Count);
        Assert.Equal(6, model.Prompts.Count); // five parts and putting them together
        Assert.All(model.Prompts, p => Assert.True(p.Length < 8000));
        var sent = string.Concat(model.Prompts);
        Assert.Contains("PRINCIPIO", sent);
        Assert.Contains("FINAL", sent);
    }

    [Fact]
    public async Task TheTextOfAProjectDoesNotGoOnToTheCloudWithoutAsking()
    {
        var ai = new AiSettings { Provider = LlmClientFactory.Claude, ClaudeModel = "claude-x", AskBeforeFallback = false, LmStudioUrl = "http://127.0.0.1:9" };
        ai.TaskModels[AiTasks.Projects] = LlmClientFactory.LmStudio + "|local";
        var asked = 0;
        var problems = new List<string>();
        var (client, model) = AiClientFactory.Create(ai, _ => "clave", problems, AiTasks.Projects, _ => { asked++; return Task.FromResult(false); });
        Assert.Empty(problems);
        Assert.True(AiClientFactory.UsesLocalModel(ai, AiTasks.Projects));
        await Assert.ThrowsAsync<LlmException>(() => client.CompleteAsync("s", "p", model, 0, CancellationToken.None));
        Assert.Equal(1, asked);
    }

    /// <summary>A project with a draft and two sources about the windmills, one the model reads and one it does not.</summary>
    Project ProjectWithSources()
    {
        AddBase("Docs");
        var project = Project.Create(Path.Combine(_inbox, "Proyectos", "Ginebra"));
        project.Subject = new List<string> { "Schiedam" };
        project.Topics = new List<ProjectTopic> { Topic("Molinos", "molino", "windmill"), Topic("Exportación", "exportación") };
        project.Save();
        Write("Inbox/Proyectos/Ginebra/Ginebra.md", "Los molinos de Schiedam medían unos 33 metros.");
        // Paragraphs long enough to be passages of their own (AskService.Chunk joins the short ones)
        var filler = string.Concat(Enumerable.Repeat("Relleno sin interés. ", 45));
        Write("nube/Docs/molinos.txt", filler + "\n\nEl molino De Noord de Schiedam mide 44 metros y es el más alto del mundo. Se construyó en 1803.\n\n" + filler.Replace("Relleno", "Otra cosa"));
        Write("nube/Docs/otro.txt", "Un windmill de Schiedam muele grano.");
        foreach (var name in new[] { "molinos.txt", "otro.txt" })
            project.Sources.Add(new ProjectSource { Path = "{Nube}/Docs/" + name, Base = "Docs", Topic = "Molinos", Passage = "Schiedam", Terms = new List<string> { "molino" } });
        project.Sources.Add(new ProjectSource { Path = "{Nube}/Docs/ya-no.txt", Base = "Docs", Topic = "Molinos" });
        project.Save();
        return project;
    }

    Task<string> ReportAsync(Project project, FakeModel model, CancellationToken ct = default) =>
        ProjectReport.WriteAsync(_catalog, project, _places, ProjectText.Read(_catalog, project.Folder, ct), model, "m", p => "scrinium://doc/" + Path.GetFileNameWithoutExtension(p), null, ct);

    [Fact]
    public async Task TheReportIsOfTheSourcesAndItsLinksAndQuotesAreTheProgramsOwn()
    {
        var project = ProjectWithSources();
        var model = new FakeModel(24000,
            """{"aporta":"Da la altura real del molino.","datos":[{"dato":"De Noord mide 44 metros","fragmento":1,"en_borrador":false},{"dato":"Inventado","fragmento":9}],"contradicciones":[{"borrador":"unos 33 metros","documento":"44 metros","fragmento":"1"}]}""",
            "no es JSON", "tampoco",
            "<think>x</think>## Título\nEl molino más alto mide 44 metros [1], según [7] y [una web](https://x.example).",
            "Hay datos nuevos sobre los molinos [1, 7].");
        var path = await ReportAsync(project, model);

        Assert.Equal(Path.Combine(project.Folder, "Informes"), Path.GetDirectoryName(path));
        Assert.StartsWith("Informe ", Path.GetFileName(path));
        var text = File.ReadAllText(path);
        Assert.Contains("fuentes: 2", text);
        Assert.Contains("El molino más alto mide 44 metros [&#91;1&#93;](scrinium://doc/molinos), según y una web.", text);
        Assert.DoesNotContain("[7]", text);
        Assert.DoesNotContain("Título", text);
        Assert.Contains("Hay datos nuevos sobre los molinos [&#91;1&#93;](scrinium://doc/molinos).", text);
        // The quote is the sentence of the document, not what the model says
        Assert.Contains("> El molino De Noord de Schiedam mide 44 metros y es el más alto del mundo.", text);
        Assert.Contains("- De Noord mide 44 metros [&#91;1&#93;](scrinium://doc/molinos)", text);
        Assert.DoesNotContain("Inventado", text);
        Assert.Contains("**Borrador:** unos 33 metros", text);
        Assert.Contains("- Exportación", text); // a topic with no source
        Assert.Contains("ya-no.txt", text.Substring(text.IndexOf("## Avisos")));
        Assert.Contains("otro.txt. Salen solo con su fragmento", text);
        Assert.DoesNotContain("El borrador es largo", text);
        Assert.Contains("2. [otro.txt](scrinium://doc/otro) · Docs", text);
        // The draft and only the chosen passages go to the model
        Assert.Contains("unos 33 metros", model.Prompts[0]);
        Assert.Contains("[1] El molino De Noord", model.Prompts[0]);
        Assert.DoesNotContain("Otra cosa", model.Prompts[0]);
        // The topic is written from the card the model gave, without the source it could not read
        Assert.Contains("[1] «molinos.txt»: Da la altura real del molino.", model.Prompts[3]);
        Assert.DoesNotContain("otro.txt", model.Prompts[3]);

        // Another report is another file, and the first one stays
        var again = await ReportAsync(project, model);
        Assert.NotEqual(path, again);
        Assert.True(File.Exists(path));
        // Reports are not indexed, so the next search does not bring them
        await IndexAsync();
        Assert.DoesNotContain((await _catalog.SearchAsync(_catalog.Targets(_definitions), "metros", 20, CancellationToken.None)).Hits, h => h.FullPath.Contains("Informes"));
    }

    [Fact]
    public void TheLastReportIsKnownByItsName()
    {
        var folder = Path.Combine(_inbox, "Proyectos", "Uno");
        Assert.Null(ProjectReport.Last(folder));
        Write("Inbox/Proyectos/Uno/Informes/Fuentes.md", "x");
        Assert.Null(ProjectReport.Last(folder));
        Write("Inbox/Proyectos/Uno/Informes/Informe 2026-12-20 1830.md", "x");
        Write("Inbox/Proyectos/Uno/Informes/Informe 2026-12-21 0905 (2).md", "x");
        Write("Inbox/Proyectos/Uno/Informes/Informe para Ana.md", "x");
        Assert.Equal(new DateTime(2026, 12, 21, 9, 5, 0), ProjectReport.Last(folder));
    }

    [Fact]
    public async Task StoppingTheReportLeavesNoHalfReport()
    {
        var project = ProjectWithSources();
        using var cts = new CancellationTokenSource();
        var model = new FakeModel(24000, """{"aporta":"x","datos":[]}""") { OnCall = n => { if (n == 2) cts.Cancel(); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReportAsync(project, model, cts.Token));
        Assert.False(Directory.Exists(Path.Combine(project.Folder, "Informes")) && Directory.EnumerateFiles(Path.Combine(project.Folder, "Informes"), "Informe *").Any());
        project.Sources.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReportAsync(project, model));
    }
}
