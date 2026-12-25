using Scrinium.Core;
using Xunit;

public sealed class RuleRunnerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-rules-" + Guid.NewGuid().ToString("N"));
    readonly string _inbox;
    readonly string _nube;
    readonly RuleRunnerOptions _options;

    public RuleRunnerTests()
    {
        _inbox = Directory.CreateDirectory(Path.Combine(_dir, "Inbox")).FullName;
        _nube = Directory.CreateDirectory(Path.Combine(_dir, "nube")).FullName;
        _options = new RuleRunnerOptions { Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Nube"] = _nube } };
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string Touch(string folder, string name, string text = "x")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    static AutoRule Rule(string name, string action, string extensions = "", string destination = "", string pattern = "", bool stop = true) =>
        new AutoRule { Name = name, Action = action, Extensions = extensions, Destination = destination, RenamePattern = pattern, StopAfter = stop };

    [Fact]
    public void AMoveRuleMovesTheMatchingFileAndReportsIt()
    {
        var pdf = Touch(_inbox, "a.pdf");
        var txt = Touch(_inbox, "b.txt");
        var outcome = RuleRunner.Apply(new[] { pdf, txt }, new[] { Rule("pdfs", "Move", "pdf", "{Nube}/PDF") }, _options);

        Assert.Equal(1, outcome.Moved.Count);
        Assert.Equal(Path.Combine(_nube, "PDF", "a.pdf"), outcome.Moved[0].Value);
        Assert.True(File.Exists(Path.Combine(_nube, "PDF", "a.pdf")));
        Assert.False(File.Exists(pdf));
        Assert.True(File.Exists(txt));
        Assert.Equal(1, outcome.Skipped);
        Assert.Equal("pdfs", outcome.FirstRule);
    }

    [Fact]
    public void AChainRenamesThenMovesTheRenamedFile()
    {
        var file = Touch(_inbox, "informe.pdf");
        var rules = new[] { Rule("renombrar", "Rename", "pdf", pattern: "2026 - {name}", stop: false), Rule("archivar", "Move", "pdf", "{Nube}/Archivo") };
        var outcome = RuleRunner.Apply(new[] { file }, rules, _options);

        Assert.True(File.Exists(Path.Combine(_nube, "Archivo", "2026 - informe.pdf")));
        Assert.Single(outcome.Renamed);
        Assert.Single(outcome.Moved);
        Assert.Equal(new[] { "Rename", "Move" }, outcome.Ops.Select(o => o.Kind));
    }

    [Fact]
    public void AStopRuleEndsTheChain()
    {
        var file = Touch(_inbox, "a.pdf");
        var rules = new[] { Rule("primera", "Copy", "pdf", "{Nube}/A", stop: true), Rule("segunda", "Move", "pdf", "{Nube}/B") };
        var outcome = RuleRunner.Apply(new[] { file }, rules, _options);

        Assert.Single(outcome.Copied);
        Assert.Empty(outcome.Moved);
        Assert.True(File.Exists(file)); // copied, not moved
    }

    [Fact]
    public void ADeriveRuleOnlyQueuesAJobWhoseFileFollowsLaterRules()
    {
        var file = Touch(_inbox, "libro.pdf");
        var rules = new[] { Rule("ocr", "Ocr", "pdf", stop: false), Rule("archivar", "Move", "pdf", "{Nube}/Libros") };
        var outcome = RuleRunner.Apply(new[] { file }, rules, _options);

        var job = Assert.Single(outcome.Derive);
        Assert.Equal("Ocr", job.Action);
        Assert.Equal(Path.Combine(_nube, "Libros", "libro.pdf"), job.Path); // where the chain left it
        Assert.Equal(file, job.Origin);
        Assert.Null(job.Folder);
    }

    [Fact]
    public void ADryRunChangesNothing()
    {
        var file = Touch(_inbox, "a.pdf");
        _options.DryRun = true;
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("mover", "Move", "pdf", "{Nube}/X") }, _options);

        Assert.Single(outcome.Moved);
        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(Path.Combine(_nube, "X")));
    }

    [Fact]
    public void ARepeatedNameGetsANumber()
    {
        Touch(Path.Combine(_nube, "X"), "a.pdf");
        var file = Touch(_inbox, "a.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("mover", "Move", "pdf", "{Nube}/X") }, _options);
        Assert.Equal(Path.Combine(_nube, "X", "a (2).pdf"), outcome.Moved[0].Value);
    }

    [Fact]
    public void ADestinationOverlappingTheAppsOwnFoldersIsRefused()
    {
        var data = Directory.CreateDirectory(Path.Combine(_nube, "datos")).FullName;
        _options.BlockedRoots = new[] { data };
        var file = Touch(_inbox, "a.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("mal", "Move", "pdf", "{Nube}/datos/dentro") }, _options);

        Assert.Single(outcome.Errors);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void AnInboxInsideTheDataFolderIsStillAValidDestination()
    {
        var data = Directory.CreateDirectory(Path.Combine(_nube, "datos")).FullName;
        var inbox = Directory.CreateDirectory(Path.Combine(data, "Inbox")).FullName;
        _options.BlockedRoots = new[] { data };
        _options.InboxRoot = inbox;
        var file = Touch(_inbox, "a.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("al inbox", "Move", "pdf", "{Nube}/datos/Inbox/Facturas") }, _options);

        Assert.Empty(outcome.Errors);
        Assert.True(File.Exists(Path.Combine(inbox, "Facturas", "a.pdf")));
    }

    [Theory]
    [InlineData("{Nube}/datos")]
    [InlineData("{Nube}/datos/Indexes")]
    public void TheRestOfTheDataFolderStaysRefusedWhenTheInboxIsInside(string destination)
    {
        var data = Directory.CreateDirectory(Path.Combine(_nube, "datos")).FullName;
        _options.BlockedRoots = new[] { data };
        _options.InboxRoot = Directory.CreateDirectory(Path.Combine(data, "Inbox")).FullName;
        var file = Touch(_inbox, "a.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("mal", "Move", "pdf", destination) }, _options);

        Assert.Single(outcome.Errors);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void ADestinationThatClimbsOutIsRefused()
    {
        var file = Touch(_inbox, "a.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("mal", "Move", "pdf", "{Nube}/../fuera") }, _options);
        Assert.Single(outcome.Errors);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void RulesOnlyTouchFilesInsideTheManagedFolders()
    {
        var outside = Touch(Path.Combine(_dir, "otra"), "a.pdf");
        var inside = Touch(_inbox, "b.pdf");
        _options.ManagedRoots = new[] { _inbox };
        var outcome = RuleRunner.Apply(new[] { outside, inside }, new[] { Rule("mover", "Move", "pdf", "{Nube}/X") }, _options);

        Assert.Single(outcome.Moved);
        Assert.True(File.Exists(outside));
        Assert.Equal(1, outcome.Skipped);
    }

    [Fact]
    public void ArchiveByDateGoesLastAndOnlyForWhatNoRuleHandled()
    {
        var archive = Directory.CreateDirectory(Path.Combine(_nube, "Archivo")).FullName;
        _options.ArchiveFolder = archive;
        _options.ArchiveSubfolder = "scraps";
        var handled = Touch(_inbox, "a.pdf");
        var rest = Touch(_inbox, "b.txt");
        var outcome = RuleRunner.Apply(new[] { handled, rest }, new[] { Rule("pdfs", "Move", "pdf", "{Nube}/PDF") }, _options);

        var created = File.GetCreationTime(Path.Combine(_nube, "Archivo", "scraps", DateTime.Now.Year.ToString("0000"), DateTime.Now.Month.ToString("00"), "b.txt"));
        Assert.True(created.Year > 2000);
        Assert.Equal(2, outcome.Moved.Count);
        Assert.Equal("pdfs", outcome.FirstRule);
    }

    [Theory]
    [InlineData("Scraps\\")]
    [InlineData("..\\Scraps")]
    [InlineData("../Scraps")]
    public void ArchiveByDateAcceptsTheSubfolderFormsItIsGiven(string subfolder)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_nube, "ZZ")).FullName;
        _options.ArchiveFolder = folder;
        _options.ArchiveSubfolder = subfolder;
        var file = Touch(folder, "a.pdf");
        var created = File.GetCreationTime(file);
        var expected = Path.GetFullPath(Path.Combine(subfolder.StartsWith("..") ? _nube : folder, "Scraps", created.Year.ToString("0000"), created.Month.ToString("00"), "a.pdf"));

        var outcome = RuleRunner.Apply(new[] { file }, Array.Empty<AutoRule>(), _options);

        Assert.Empty(outcome.Errors);
        Assert.Equal(expected, Assert.Single(outcome.Moved).Value);
        Assert.True(File.Exists(expected));
    }

    [Fact]
    public void ArchiveProblemRefusesFullPathsAndWhatLeavesTheBases()
    {
        var folder = Path.Combine(_nube, "ZZ");
        var bases = new[] { _nube };
        Assert.Null(RuleRunner.ArchiveProblem(folder, "Scraps\\", bases));
        Assert.Null(RuleRunner.ArchiveProblem(folder, "..\\Scraps", bases));
        Assert.Null(RuleRunner.ArchiveProblem(folder, "", bases));
        Assert.NotNull(RuleRunner.ArchiveProblem(folder, Path.Combine(_nube, "Scraps"), bases));
        Assert.NotNull(RuleRunner.ArchiveProblem(folder, "D:\\x", bases));
        Assert.NotNull(RuleRunner.ArchiveProblem(folder, "..\\..\\Fuera", bases));
    }

    [Fact]
    public void ARuleThatOnlyMakesADocumentDoesNotStopTheArchive()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_nube, "Scrapbook")).FullName;
        _options.ArchiveFolder = folder;
        _options.ArchiveSubfolder = "Scraps";
        _options.InboxRoot = _inbox;
        var file = Touch(_inbox, "a.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("resumir", "Summarize", "pdf", "{Inbox}") }, _options);

        Assert.Empty(outcome.Errors);
        var moved = Assert.Single(outcome.Moved).Value;
        Assert.StartsWith(Path.Combine(folder, "Scraps"), moved);
        Assert.True(File.Exists(moved));
        Assert.Equal(moved, Assert.Single(outcome.Derive).Path); // the summary is made from where the file ended up
    }

    [Fact]
    public void TheInboxWorksAsADestinationWithoutBeingAnAlias()
    {
        _options.InboxRoot = _inbox;
        var outcome = RuleRunner.Apply(new[] { Touch(_nube, "a.pdf") }, new[] { Rule("resumir", "Summarize", "pdf", "{Inbox}") }, _options);

        Assert.Empty(outcome.Errors);
        Assert.Equal(Path.GetFullPath(_inbox), Path.GetFullPath(Assert.Single(outcome.Derive).Folder));
    }

    [Fact]
    public void ACaseOnlyRenameKeepsTheFile()
    {
        var file = Touch(_inbox, "informe.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("mayus", "Rename", "pdf", pattern: "INFORME") }, _options);

        Assert.Empty(outcome.Errors);
        Assert.Contains(Directory.GetFiles(_inbox), f => Path.GetFileName(f) == "INFORME.pdf" || Path.GetFileName(f) == "informe.pdf" || Path.GetFileName(f).StartsWith("INFORME"));
        Assert.Single(Directory.GetFiles(_inbox));
    }

    [Fact]
    public void AnInvalidRuleIsIgnored()
    {
        var file = Touch(_inbox, "a.pdf");
        var outcome = RuleRunner.Apply(new[] { file }, new[] { Rule("sin destino", "Move", "pdf", "") }, _options);
        Assert.Empty(outcome.Moved);
        Assert.True(File.Exists(file));
    }
}

public sealed class DeriveJobRunnerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-derive-" + Guid.NewGuid().ToString("N"));
    public DeriveJobRunnerTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string File_(string name) { var p = Path.Combine(_dir, name); File.WriteAllText(p, "x"); return p; }

    [Fact]
    public async Task JobsRunOneAtATimeAndEachResultIsReported()
    {
        var jobs = new List<DeriveJob>
        {
            new DeriveJob { Rule = "r", Action = "Summarize", Path = File_("a.pdf") },
            new DeriveJob { Rule = "r", Action = "Ocr", Path = File_("b.pdf"), Folder = Path.Combine(_dir, "salida") },
            new DeriveJob { Rule = "r", Action = "Translate", Path = Path.Combine(_dir, "ya-no-esta.pdf") },
        };
        var running = 0; var maxRunning = 0; var madeIn = new List<string>(); var related = new List<(string Origin, string Derived, string Kind)>();
        var runner = new DeriveJobRunner();

        var batch = await runner.RunAsync(jobs, async (job, folder, progress) =>
        {
            maxRunning = Math.Max(maxRunning, Interlocked.Increment(ref running));
            await Task.Delay(20);
            Interlocked.Decrement(ref running);
            madeIn.Add(folder);
            return job.Action == "Ocr" ? new DeriveResult { Skipped = "ya tiene texto" } : new DeriveResult { Path = Path.Combine(folder, Path.GetFileNameWithoutExtension(job.Path) + ".md") };
        }, null, (job, path) => related.Add((job.Path, path, DeriveJobRunner.RelationKind(job.Action))));

        Assert.Equal(1, maxRunning);
        Assert.Single(batch.Created);
        Assert.Equal(_dir, madeIn[0]);
        Assert.True(Directory.Exists(Path.Combine(_dir, "salida"))); // the rule's folder is made
        Assert.Contains("b.pdf: ya tiene texto", batch.Notes);
        Assert.Contains("ya-no-esta.pdf: el fichero ya no está", batch.Notes);
        Assert.Equal(("resumen"), related.Single().Kind);
        Assert.StartsWith("Reglas: 1 documento(s) creado(s) — ", batch.Summary);
    }

    [Fact]
    public async Task AFailingJobDoesNotStopTheOthers()
    {
        var jobs = new List<DeriveJob>
        {
            new DeriveJob { Rule = "r", Action = "Ocr", Path = File_("a.pdf") },
            new DeriveJob { Rule = "r", Action = "Summarize", Path = File_("b.pdf") },
        };
        var batch = await new DeriveJobRunner().RunAsync(jobs, (job, folder, progress) =>
            job.Action == "Ocr" ? throw new InvalidOperationException("sin idiomas de OCR") : Task.FromResult(new DeriveResult { Path = Path.Combine(folder, "b.md") }), null, null);

        Assert.Single(batch.Created);
        Assert.Contains("a.pdf: sin idiomas de OCR", batch.Notes);
    }

    [Fact]
    public void EachActionLeavesItsKindOfLink()
    {
        Assert.Equal(new[] { "ocr", "resumen", "transcripción", "traducción" },
            new[] { "Ocr", "Summarize", "Transcribe", "Translate" }.Select(DeriveJobRunner.RelationKind));
    }
}

public sealed class InboxArrivalsTests : IDisposable
{
    readonly string _inbox = Path.Combine(Path.GetTempPath(), "scrinium-arrivals-" + Guid.NewGuid().ToString("N"));
    public InboxArrivalsTests() { Directory.CreateDirectory(_inbox); }
    public void Dispose() { try { Directory.Delete(_inbox, true); } catch (IOException) { } }

    [Fact]
    public async Task OnlyNewFilesArriveAndOnlyOnce()
    {
        File.WriteAllText(Path.Combine(_inbox, "viejo.txt"), "ya estaba");
        var ready = new List<string>();
        using var arrivals = new InboxArrivals(batch => { lock (ready) ready.AddRange(batch); return Task.CompletedTask; },
            TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(200));
        arrivals.Start(_inbox, watch: true);

        File.WriteAllText(Path.Combine(_inbox, "nuevo.txt"), "llega");
        File.WriteAllText(Path.Combine(_inbox, "~temporal.tmp"), "no");
        File.WriteAllText(Path.Combine(_inbox, ".oculto"), "no");

        for (var i = 0; i < 100 && ready.Count == 0; i++) await Task.Delay(50);
        await Task.Delay(700); // long enough for the periodic read to offer it again, if it were going to

        lock (ready) Assert.Equal(new[] { Path.Combine(_inbox, "nuevo.txt") }, ready.ToArray());
    }

    [Fact]
    public async Task WhatARuleProducedIsNotProcessedAgain()
    {
        var ready = new List<string>();
        using var arrivals = new InboxArrivals(batch => { lock (ready) ready.AddRange(batch); return Task.CompletedTask; },
            TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(200));
        arrivals.Start(_inbox, watch: true);
        var made = Path.Combine(_inbox, "resumen.md");
        arrivals.MarkHandled(new[] { made });
        File.WriteAllText(made, "hecho por una regla");

        await Task.Delay(900);
        lock (ready) Assert.Empty(ready);
        Assert.True(arrivals.IsHandled(made));
    }

    [Fact]
    public async Task WithoutWatchingNothingArrivesButTheCurrentFilesAreRemembered()
    {
        var path = Path.Combine(_inbox, "a.txt");
        File.WriteAllText(path, "x");
        var ready = new List<string>();
        using var arrivals = new InboxArrivals(batch => { lock (ready) ready.AddRange(batch); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(80));
        arrivals.Start(_inbox, watch: false);
        await Task.Delay(300);

        Assert.Null(arrivals.Folder);
        Assert.True(arrivals.IsHandled(path)); // a rule switched on later does not process the old files
        lock (ready) Assert.Empty(ready);
    }
}
