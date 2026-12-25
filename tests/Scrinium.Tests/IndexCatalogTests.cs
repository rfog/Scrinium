using Scrinium.Core.Platform;
using Scrinium.Core;
using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Xunit;

public sealed class IndexCatalogTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "scrinium-index-" + Guid.NewGuid().ToString("N"));
    readonly string _base;
    readonly string _inbox;
    readonly IndexDefinition _definition;
    readonly IndexCatalog _catalog;

    public IndexCatalogTests()
    {
        _base = Directory.CreateDirectory(Path.Combine(_dir, "base")).FullName;
        _inbox = Directory.CreateDirectory(Path.Combine(_dir, "Inbox")).FullName;
        _definition = new IndexDefinition { Name = "Docs", BaseRoot = _base, PortableId = "{Nube}/Docs" };
        _catalog = new IndexCatalog(() => new[] { _definition }, () => Path.Combine(_dir, "indexes"), new FolderIndexer(ExtractorRegistry.CreateDefault()),
            ExtractorRegistry.CreateDefault(), () => _inbox);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string Write(string relative, string text)
    {
        var path = Path.Combine(_base, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task AnIndexCanBeSearchedOnlyOnceItHasBeenBuilt()
    {
        Write("a.txt", "las arañas tejen telas de seda");
        Assert.Empty(_catalog.Targets(new[] { _definition }));

        await _catalog.UpdateAsync(_definition, rebuild: false, progress: null, CancellationToken.None);

        var targets = _catalog.Targets(new[] { _definition });
        Assert.Single(targets);
        var result = await _catalog.SearchAsync(targets, "seda", 10, CancellationToken.None);
        Assert.Single(result.Hits);
        Assert.Contains("a.txt", result.Hits[0].RelativePath);
    }

    [Fact]
    public async Task OnLinuxTwoNamesThatDifferOnlyInCaseAreTwoFiles()
    {
        if (!OperatingSystem.IsLinux()) return;
        Write("Doc.txt", "palabra mayusculas");
        Write("doc.txt", "palabra minusculas");
        Write("Sub/a.txt", "carpeta arriba");
        Write("sub/a.txt", "carpeta abajo");

        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        var targets = _catalog.Targets(new[] { _definition });
        Assert.Equal(2, (await _catalog.SearchAsync(targets, "palabra", 10, CancellationToken.None)).Hits.Count);
        Assert.Single((await _catalog.SearchAsync(targets, "mayusculas", 10, CancellationToken.None)).Hits);
        Assert.Equal(2, (await _catalog.SearchAsync(targets, "carpeta", 10, CancellationToken.None)).Hits.Count);

        // Removing one leaves the other, also in a pass limited to the folders touched
        File.Delete(Path.Combine(_base, "Doc.txt"));
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Empty((await _catalog.SearchAsync(targets, "mayusculas", 10, CancellationToken.None)).Hits);
        Assert.Single((await _catalog.SearchAsync(targets, "minusculas", 10, CancellationToken.None)).Hits);

        Assert.Equal(3, FileVerifier.Scan(_base, null, CancellationToken.None).Count);
        Assert.False(FileOps.SamePath(Path.Combine(_base, "Sub"), Path.Combine(_base, "sub")));
        Assert.False(FileOps.IsSameOrInside(Path.Combine(_base, "sub", "a.txt"), Path.Combine(_base, "Sub")));
    }

    sealed class RecordingLog : IAppLog
    {
        public readonly System.Collections.Concurrent.ConcurrentBag<string> Lines = new();
        public void Info(string message) => Lines.Add(message);
        public void Warn(string message, Exception ex = null) => Lines.Add(message);
        public void Error(string message, Exception ex = null) => Lines.Add(message);
    }

    [Fact]
    public async Task AFileThatCannotBeReadIsLoggedWithItsRealPath()
    {
        Write("Sub/Dir/roto.pdf", "esto no es un PDF");
        var log = new RecordingLog();
        var previous = PlatformServices.Log;
        PlatformServices.Log = log;
        try { await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None); }
        finally { PlatformServices.Log = previous; }

        // Windows-style separators in the log made a path on the Mac or Linux look wrong, and it could not be pasted anywhere
        Assert.Contains(log.Lines, line => line.Contains(Path.Combine(_base, "Sub", "Dir", "roto.pdf")));
    }

    [Fact]
    public async Task TheIndexHoldsTheTextOfAFileUntilItChanges()
    {
        var file = Write("b.txt", "contenido original");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        Assert.Contains("contenido original", _catalog.TryGetIndexedContent(file));
        Assert.Null(_catalog.TryGetIndexedContent(Path.Combine(_dir, "fuera.txt")));

        await Task.Delay(1100);
        File.WriteAllText(file, "contenido cambiado después");
        Assert.Null(_catalog.TryGetIndexedContent(file)); // changed since: not what the index holds
    }

    [Fact]
    public async Task AfterAMoveOnlyTheFoldersInvolvedAreRefreshedAndOnlyInBuiltIndexes()
    {
        var first = Write("uno/a.txt", "alfa");
        // Not built yet: nothing is refreshed (a move must not start a whole indexing)
        Assert.Empty(await _catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(first, first) }, moved: false));

        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        var added = Write("dos/b.txt", "bravo nuevo");
        var other = Write("uno/c.txt", "charlie nuevo");

        var updated = await _catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(added, added) }, moved: false);
        Assert.Equal(new[] { "Docs" }, updated);

        var targets = _catalog.Targets(new[] { _definition });
        Assert.Single((await _catalog.SearchAsync(targets, "bravo", 10, CancellationToken.None)).Hits);
        Assert.Empty((await _catalog.SearchAsync(targets, "charlie", 10, CancellationToken.None)).Hits); // its folder was not part of the move
    }

    [Fact]
    public async Task OnlyOneUpdateRunsAtATime()
    {
        Assert.True(_catalog.TryBeginUpdate());
        Assert.False(_catalog.TryBeginUpdate());
        _catalog.EndUpdate();
        Assert.True(_catalog.TryBeginUpdate());
        _catalog.EndUpdate();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task DeletingTheIndexOfABaseFreesItsSpace()
    {
        Write("a.txt", "algo");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        var directory = _catalog.DirectoryFor(_definition);
        Assert.True(Directory.Exists(directory));

        var freed = _catalog.DeleteIndexOf(_definition, out var message);
        Assert.True(freed > 0, message);
        Assert.False(Directory.Exists(directory));
        Assert.Empty(_catalog.Targets(new[] { _definition }));
    }

    [Fact]
    public void DefaultAndConfiguredStorageFolders()
    {
        Assert.EndsWith("Indexes", IndexCatalog.Effective(""));
        Assert.Equal("/otra", IndexCatalog.Effective("/otra"));
    }

    [Fact]
    public async Task AReaderInAnotherThreadNeverFailsWhileTheIndexIsUpdatedAndRebuilt()
    {
        for (var i = 0; i < 30; i++) Write("f" + i + ".txt", "palabra común número " + i);
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);

        var stop = false;
        var reads = 0;
        Exception failure = null;
        var reader = Task.Run(async () =>
        {
            while (!Volatile.Read(ref stop))
            {
                try
                {
                    if (_catalog.MetadataFor(_definition) == null) throw new InvalidOperationException("sin metadatos");
                    var targets = _catalog.Targets(new[] { _definition });
                    var result = await _catalog.SearchAsync(targets, "palabra", 10, CancellationToken.None);
                    if (result.Hits.Count == 0) throw new InvalidOperationException("sin resultados");
                    reads++;
                }
                catch (Exception ex) { failure = ex; return; }
            }
        });

        for (var round = 0; round < 4; round++)
        {
            Write("nuevo" + round + ".txt", "palabra añadida " + round);
            await _catalog.UpdateAsync(_definition, rebuild: round % 2 == 1, null, CancellationToken.None);
        }
        Volatile.Write(ref stop, true);
        await reader;

        Assert.Null(failure);
        Assert.True(reads > 0);
    }

    [Fact]
    public async Task AReadOnlyCatalogReadsButNeverWrites()
    {
        var file = Write("a.txt", "texto indexado");
        await _catalog.UpdateAsync(_definition, false, null, CancellationToken.None);
        _catalog.ReadOnly = true;

        Assert.False(_catalog.TryBeginUpdate());
        await Assert.ThrowsAsync<InvalidOperationException>(() => _catalog.UpdateAsync(_definition, true, null, CancellationToken.None));
        var added = Write("b.txt", "texto nuevo");
        Assert.Empty(await _catalog.UpdateAfterTransferAsync(new[] { new KeyValuePair<string, string>(added, added) }, false));
        Assert.Equal(-1, _catalog.DeleteIndexOf(_definition, out var message));
        Assert.NotNull(message);

        var result = await _catalog.SearchAsync(_catalog.Targets(new[] { _definition }), "indexado", 10, CancellationToken.None);
        Assert.Single(result.Hits);
        var again = await _catalog.SearchAsync(_catalog.Targets(new[] { _definition }), "nuevo", 10, CancellationToken.None);
        Assert.Empty(again.Hits);
    }
}
