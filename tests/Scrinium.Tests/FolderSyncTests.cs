using Scrinium.Core;
using Xunit;

namespace Scrinium.Tests;

public sealed class FolderSyncTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "scrinium-foldersync-" + Guid.NewGuid().ToString("N"));
    readonly string _a, _b, _data, _trash;
    readonly List<string> _trashed = new();
    DateTime _now = DateTime.UtcNow.AddHours(1);

    public FolderSyncTests()
    {
        _a = Directory.CreateDirectory(Path.Combine(_root, "A")).FullName;
        _b = Directory.CreateDirectory(Path.Combine(_root, "B")).FullName;
        _data = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        _trash = Directory.CreateDirectory(Path.Combine(_root, "trash")).FullName;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    FolderPair Pair(bool oneWay = false) => new() { Id = "test", Left = _a, Right = _b, OneWay = oneWay };

    FolderSyncOptions Options(bool allow = false, int max = 25) => new()
    {
        Trash = path =>
        {
            _trashed.Add(path);
            var target = Path.Combine(_trash, Guid.NewGuid().ToString("N"));
            if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target);
            return Task.CompletedTask;
        },
        AllowManyDeletes = allow,
        MaxDeletes = max,
        UtcNow = () => _now,
    };

    async Task<FolderSyncResult> Run(FolderPair pair = null, FolderSyncOptions options = null)
    {
        var result = await FolderSync.RunAsync(pair ?? Pair(), _data, options ?? Options());
        _now = _now.AddMinutes(1);
        return result;
    }

    static int _tick;

    // Each write gets its own time, well apart, so «changed» never depends on the clock's resolution
    static void Write(string folder, string rel, string text, int minutesAgo = 0)
    {
        var path = Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-60 + Interlocked.Increment(ref _tick) - minutesAgo));
    }

    static string Read(string folder, string rel) => File.ReadAllText(Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar)));
    static bool Has(string folder, string rel) => File.Exists(Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public async Task FirstSyncJoinsBothSidesWithoutDeleting()
    {
        Write(_a, "solo-a.txt", "a");
        Write(_b, "sub/solo-b.txt", "b");
        Write(_a, "igual.txt", "mismo");
        Write(_b, "igual.txt", "mismo");
        var result = await Run();
        Assert.True(result.FirstSync);
        Assert.False(result.Aborted);
        Assert.Equal("a", Read(_b, "solo-a.txt"));
        Assert.Equal("b", Read(_a, "sub/solo-b.txt"));
        Assert.Equal(1, result.ToRight);
        Assert.Equal(1, result.ToLeft);
        Assert.Equal(0, result.Conflicts);
        Assert.Empty(_trashed);
        var again = await Run();
        Assert.False(again.Changed);
    }

    [Fact]
    public async Task WorkInProgressIsNotCopied()
    {
        Write(_a, "Revista - OCR.pdf.eda16acf239e4a64ba34c5c54d7346ed.tmp.rebuilt.pdf", "a medias");
        Write(_a, "Revista - OCR.pdf.eda16acf239e4a64ba34c5c54d7346ed.tmp", "a medias");
        Write(_a, "notas.tmp.pdf", "de alguien");
        await Run();
        Assert.Equal(new[] { "notas.tmp.pdf" }, Directory.GetFiles(_b).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ChangesAndDeletionsTravelBothWays()
    {
        Write(_a, "x.txt", "1");
        Write(_a, "y.txt", "1");
        Write(_a, "z.txt", "1");
        await Run();
        Write(_a, "x.txt", "2");          // edited in A
        Write(_b, "y.txt", "2");          // edited in B
        File.Delete(Path.Combine(_b, "z.txt")); // deleted in B
        Write(_b, "nuevo.txt", "n");      // created in B
        var result = await Run();
        Assert.Equal("2", Read(_b, "x.txt"));
        Assert.Equal("2", Read(_a, "y.txt"));
        Assert.False(Has(_a, "z.txt"));
        Assert.Single(_trashed);
        Assert.Equal("n", Read(_a, "nuevo.txt"));
        Assert.Equal(1, result.Deleted);
        Assert.False((await Run()).Changed);
    }

    [Fact]
    public async Task ConflictKeepsBothVersionsOnBothSides()
    {
        Write(_a, "nota.md", "base");
        await Run();
        Write(_b, "nota.md", "de B");
        Write(_a, "nota.md", "de A, más reciente");
        var result = await Run();
        Assert.Equal(1, result.Conflicts);
        Assert.Equal("de A, más reciente", Read(_a, "nota.md"));
        Assert.Equal("de A, más reciente", Read(_b, "nota.md"));
        var copyA = Directory.GetFiles(_a, "nota (conflicto *).md").Single();
        var copyB = Directory.GetFiles(_b, "nota (conflicto *).md").Single();
        Assert.Equal("de B", File.ReadAllText(copyA));
        Assert.Equal("de B", File.ReadAllText(copyB));
        Assert.False((await Run()).Changed);
    }

    [Fact]
    public async Task FirstSyncWithDifferentFilesIsAConflictNotAnOverwrite()
    {
        Write(_b, "doc.txt", "viejo");
        Write(_a, "doc.txt", "nuevo");
        var result = await Run();
        Assert.Equal(1, result.Conflicts);
        Assert.Equal("nuevo", Read(_b, "doc.txt"));
        Assert.Equal("viejo", File.ReadAllText(Directory.GetFiles(_a, "doc (conflicto *).txt").Single()));
    }

    [Fact]
    public async Task ChangeWinsOverDeletion()
    {
        Write(_a, "f.txt", "1");
        await Run();
        File.Delete(Path.Combine(_a, "f.txt"));
        Write(_b, "f.txt", "cambiado");
        await Run();
        Assert.Equal("cambiado", Read(_a, "f.txt"));
        Assert.Empty(_trashed);
    }

    [Fact]
    public async Task ManyDeletionsStopUntilAccepted()
    {
        for (var i = 0; i < 12; i++) Write(_a, "f" + i + ".txt", "x");
        Write(_a, "queda.txt", "x");
        await Run();
        for (var i = 0; i < 12; i++) File.Delete(Path.Combine(_a, "f" + i + ".txt"));
        var stopped = await Run(options: Options(max: 5));
        Assert.True(stopped.Aborted);
        Assert.True(stopped.NeedsDeleteConfirmation);
        Assert.Equal(12, stopped.PlannedDeletes);
        Assert.True(Has(_b, "f0.txt"));
        var accepted = await Run(options: Options(allow: true, max: 5));
        Assert.False(accepted.Aborted);
        Assert.Equal(12, accepted.Deleted);
        Assert.False(Has(_b, "f0.txt"));
        Assert.True(Has(_b, "queda.txt"));
    }

    [Fact]
    public async Task AHigherLimitLetsTheSamePassThrough()
    {
        for (var i = 0; i < 30; i++) Write(_a, "f" + i + ".txt", "x");
        for (var i = 0; i < 30; i++) Write(_a, "queda" + i + ".txt", "x");
        await Run();
        for (var i = 0; i < 28; i++) File.Delete(Path.Combine(_a, "f" + i + ".txt"));
        var stopped = await Run();
        Assert.True(stopped.NeedsDeleteConfirmation);
        Assert.Contains("el límite es 25", stopped.AbortReason);
        var passed = await Run(options: Options(max: 40));
        Assert.False(passed.Aborted);
        Assert.Equal(28, passed.Deleted);
    }

    [Fact]
    public void TheMachineSettingDefaultsToTheOldLimit()
    {
        Assert.Equal(25, new MachineSettings().FolderSyncMaxDeletes);
        Assert.Equal(0, FolderSyncOptions.ClampMaxDeletes(-3));
        Assert.Equal(FolderSyncOptions.MaxDeletesLimit, FolderSyncOptions.ClampMaxDeletes(int.MaxValue));
    }

    [Fact]
    public async Task AnEmptiedOrMissingSideNeverSpreads()
    {
        Write(_a, "uno.txt", "1");
        Write(_a, "dos.txt", "2");
        Write(_a, "tres.txt", "3");
        await Run();
        foreach (var f in Directory.GetFiles(_b)) File.Delete(f);
        var result = await Run();
        Assert.True(result.Aborted);
        Assert.True(Has(_a, "uno.txt"));
        Directory.Delete(_b, true);
        var missing = await Run();
        Assert.True(missing.Aborted);
        Assert.True(Has(_a, "uno.txt"));
        Assert.Empty(_trashed);
    }

    [Fact]
    public async Task OneWayCopiesOnlyFromAAndKeepsWhatIsOnlyInB()
    {
        Write(_a, "a.txt", "1");
        Write(_b, "propio-de-b.txt", "b");
        await Run(Pair(oneWay: true));
        Assert.Equal("1", Read(_b, "a.txt"));
        Assert.False(Has(_a, "propio-de-b.txt"));
        Write(_b, "a.txt", "tocado en B");
        await Run(Pair(oneWay: true));
        Assert.Equal("1", Read(_a, "a.txt")); // nothing comes back
        Write(_a, "a.txt", "2");
        var result = await Run(Pair(oneWay: true));
        Assert.Equal(1, result.Conflicts);
        Assert.Equal("2", Read(_b, "a.txt"));
        Assert.Single(Directory.GetFiles(_b, "a (conflicto *).txt"));
        Assert.Empty(Directory.GetFiles(_a, "a (conflicto *).txt"));
        File.Delete(Path.Combine(_a, "a.txt"));
        await Run(Pair(oneWay: true));
        Assert.False(Has(_b, "a.txt"));
        Assert.True(Has(_b, "propio-de-b.txt"));
    }

    [Fact]
    public async Task SkipsJunkTemporariesLinksAndFilesBeingWritten()
    {
        Write(_a, ".DS_Store", "x");
        Write(_a, "._algo.pdf", "x");
        Write(_a, "descarga.crdownload", "x");
        Write(_a, "~$doc.docx", "x");
        Write(_a, "App.app/Contents/Info.plist", "x");
        Write(_a, ".git/config", "x");
        Write(_a, "bueno.txt", "x");
        File.WriteAllText(Path.Combine(_a, "escribiendo.txt"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(_a, "escribiendo.txt"), _now);
        if (!OperatingSystem.IsWindows()) File.CreateSymbolicLink(Path.Combine(_a, "enlace.txt"), Path.Combine(_a, "bueno.txt"));
        var result = await Run();
        Assert.Equal(new[] { "bueno.txt" }, Directory.GetFiles(_b).Select(Path.GetFileName));
        Assert.Empty(Directory.GetDirectories(_b));
        Assert.True(result.Retry);
    }

    [Fact]
    public async Task OnlineOnlyFilesAreNeitherCopiedNorDeletedElsewhere()
    {
        Write(_a, "nube.pdf", "x");
        await Run();
        Assert.True(Has(_b, "nube.pdf"));
        var options = Options();
        options.OnlineOnly = files => files.Where(f => f.Name == "nube.pdf").Select(f => f.FullName).ToHashSet();
        File.Delete(Path.Combine(_b, "nube.pdf"));
        await Run(options: options);
        Assert.True(Has(_a, "nube.pdf")); // A's is unknown (only in the cloud): B's deletion waits
        Assert.Empty(_trashed);
    }

    [Fact]
    public async Task EmptyFoldersAreCreatedAndRemoved()
    {
        Directory.CreateDirectory(Path.Combine(_a, "vacía/dentro"));
        await Run();
        Assert.True(Directory.Exists(Path.Combine(_b, "vacía/dentro")));
        Directory.Delete(Path.Combine(_a, "vacía"), true);
        var result = await Run();
        Assert.False(Directory.Exists(Path.Combine(_b, "vacía")));
        Assert.Equal(2, result.Deleted);
    }

    [Fact]
    public async Task ChangedPathsStartAgainAsAFirstSync()
    {
        Write(_a, "a.txt", "1");
        await Run();
        var other = Directory.CreateDirectory(Path.Combine(_root, "C")).FullName;
        var result = await Run(new FolderPair { Id = "test", Left = _a, Right = other });
        Assert.True(result.FirstSync);
        Assert.True(Has(other, "a.txt"));
        Assert.Empty(_trashed);
    }

    [Fact]
    public void ProblemRejectsNestedAndSharedFolders()
    {
        Directory.CreateDirectory(Path.Combine(_a, "sub"));
        Assert.NotNull(FolderSync.Problem(new FolderPair { Left = _a, Right = Path.Combine(_a, "sub") }, null));
        Assert.NotNull(FolderSync.Problem(new FolderPair { Left = _a, Right = _a }, null));
        var existing = new FolderPair { Id = "otra", Left = _a, Right = _b };
        var c = Directory.CreateDirectory(Path.Combine(_root, "C")).FullName;
        Assert.NotNull(FolderSync.Problem(new FolderPair { Left = Path.Combine(_a, "sub"), Right = c }, new[] { existing }));
        Assert.Null(FolderSync.Problem(new FolderPair { Left = c, Right = _trash }, new[] { existing }));
        Assert.NotNull(FolderSync.Problem(new FolderPair { Left = c, Right = Path.Combine(_root, "no-existe") }, null));
    }

    [Fact]
    public async Task DryRunTouchesNothing()
    {
        Write(_a, "a.txt", "1");
        var result = await Run(options: new FolderSyncOptions { DryRun = true, UtcNow = () => _now });
        Assert.Contains("A → B: a.txt", result.Changes);
        Assert.False(Has(_b, "a.txt"));
        Assert.False(File.Exists(FolderSync.StateFile(_data, Pair())));
    }

    [Fact]
    public async Task SecondPassAtTheSameTimeIsBusy()
    {
        Write(_a, "a.txt", "1");
        Directory.CreateDirectory(Path.Combine(_data, FolderSync.StateFolderName));
        using (new FileStream(Path.Combine(_data, FolderSync.StateFolderName, "test.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var result = await Run();
            Assert.True(result.Busy);
            Assert.False(Has(_b, "a.txt"));
        }
    }

    [Fact]
    public async Task ServiceSyncsShortlyAfterAChange()
    {
        using var service = new FolderSyncService(_data, () => new FolderSyncOptions { Settle = TimeSpan.Zero, Trash = _ => Task.CompletedTask }, null);
        var done = new TaskCompletionSource<FolderSyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Completed += r => { if (r.ToRight > 0) done.TrySetResult(r); };
        service.Configure(new[] { Pair() }, 0, startSoon: false);
        await Task.Delay(500);
        File.WriteAllText(Path.Combine(_a, "vigilado.txt"), "hola");
        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.Same(done.Task, finished);
        Assert.Equal("hola", Read(_b, "vigilado.txt"));
    }
}
