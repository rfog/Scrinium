using System.Text;
using Scrinium.Core;
using Xunit;

public sealed class MacJunkTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "scrinium-macjunk-" + Guid.NewGuid().ToString("N"));

    public MacJunkTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    string Write(string relative, byte[] content = null)
    {
        var path = Path.GetFullPath(Path.Combine(_root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, content ?? new byte[] { 1, 2, 3 });
        return path;
    }

    /// <summary>An AppleDouble file: the header, its entries as (id, length), and whatever follows.</summary>
    static byte[] AppleDouble(string tail = "", params (uint Id, uint Length)[] entries)
    {
        var data = new List<byte> { 0x00, 0x05, 0x16, 0x07, 0x00, 0x02, 0x00, 0x00 };
        data.AddRange(new byte[16]);
        data.Add((byte)(entries.Length >> 8));
        data.Add((byte)entries.Length);
        foreach (var (id, length) in entries)
        {
            data.AddRange(BigEndian(id));
            data.AddRange(BigEndian(100));
            data.AddRange(BigEndian(length));
        }
        data.AddRange(Encoding.ASCII.GetBytes(tail));
        return data.ToArray();
    }

    static byte[] BigEndian(uint value) => new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };

    MacJunkScanResult Scan(bool forMac = false) => MacJunkFinder.Scan(new[] { new MacJunkScope("Base", _root) }, forMac);

    MacJunkItem Find(MacJunkScanResult result, string name) => Assert.Single(result.Items, i => i.Name == name);

    [Fact]
    public void FindsTheKnownFilesAndFoldersInSubfolders()
    {
        Write(".DS_Store");
        Write("a/b/.LSOverride");
        Write("a/.apdisk");
        Write("a/.Spotlight-V100/Store/x.db");
        Write(".fseventsd/0001");
        Write(".TemporaryItems/t");
        Write(".Trashes/501/borrado.pdf");
        Write(".AppleDouble/doc.pdf");
        Write(".AppleDB/cnid.db");
        Write(".AppleDesktop/x");
        Write("__MACOSX/._doc.pdf", AppleDouble());
        Write("a/._doc.pdf", AppleDouble());

        var names = Scan().Items.Select(i => i.Name).ToHashSet();
        Assert.Equal(new[] { ".DS_Store", ".LSOverride", ".apdisk", ".Spotlight-V100", ".fseventsd", ".TemporaryItems", ".Trashes", ".AppleDouble", ".AppleDB", ".AppleDesktop", "__MACOSX", "._doc.pdf" }.ToHashSet(), names);
    }

    [Fact]
    public void LeavesAloneWhatOnlyLooksLikeJunk()
    {
        Write("DS_Store.txt");
        Write(".DS_Store.bak");
        Write("._");
        Write(".localized");
        Write(".VolumeIcon.icns");
        Write("Temporary Items/informe.pdf");
        Write("Network Trash Folder/nota.txt");
        Write(".DocumentRevisions-V100/v.db");
        Write("documento._pdf");

        Assert.Empty(Scan().Items);
    }

    [Fact]
    public void ADotUnderscoreFileThatIsNotAppleDoubleIsNotJunk()
    {
        Write("._mio.txt", Encoding.UTF8.GetBytes("mis notas, que se llaman así por lo que sea"));
        Write("._singular", new byte[] { 0x00, 0x05, 0x16, 0x00, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }); // AppleSingle holds the file itself

        var result = Scan();
        Assert.Empty(result.Items);
        Assert.Equal(2, result.ForeignDotUnderscore);
    }

    [Fact]
    public void AnEmptyDotUnderscoreFileIsJunk()
    {
        Write("._vacio", Array.Empty<byte>());
        Assert.True(Find(Scan(), "._vacio").Recommended);
    }

    [Fact]
    public void AppleDoubleWithAFileBesideItIsRecommendedOutsideTheMacOnly()
    {
        Write("doc.pdf");
        Write("._doc.pdf", AppleDouble("", (9, 3700)));

        Assert.True(Find(Scan(forMac: false), "._doc.pdf").Recommended);
        Assert.False(Find(Scan(forMac: true), "._doc.pdf").Recommended);
    }

    [Fact]
    public void OrphanAppleDoubleIsRecommendedEverywhere()
    {
        Write("._ya-no-esta.pdf", AppleDouble("", (9, 3700)));

        Assert.True(Find(Scan(forMac: false), "._ya-no-esta.pdf").Recommended);
        Assert.True(Find(Scan(forMac: true), "._ya-no-esta.pdf").Recommended);
    }

    [Fact]
    public void AppleDoubleAlongsideAFolderCountsAsAccompanied()
    {
        Directory.CreateDirectory(Path.Combine(_root, "carpeta"));
        Write("._carpeta", AppleDouble("", (9, 32)));
        Assert.False(Find(Scan(forMac: true), "._carpeta").Recommended);
    }

    [Theory]
    [InlineData(2u, "")]                                                  // resource fork
    [InlineData(4u, "")]                                                  // Finder comment
    [InlineData(9u, "com.apple.metadata:_kMDItemUserTags bplist00")]      // Finder tags
    [InlineData(9u, "com.apple.metadata:kMDItemFinderComment bplist00")]
    public void AppleDoubleWithUserDataIsNeverRecommended(uint id, string tail)
    {
        // An orphan on purpose: even without a file beside it, what it holds can only be recovered from here
        Write("._etiquetado.pdf", AppleDouble(tail, (id, 200)));

        var item = Find(Scan(forMac: false), "._etiquetado.pdf");
        Assert.False(item.Recommended);
        Assert.NotEmpty(item.Note);
    }

    [Fact]
    public void AnEmptyResourceForkEntryDoesNotCount()
    {
        Write("._doc", AppleDouble("", (2, 0), (9, 32)));
        Assert.True(Find(Scan(), "._doc").Recommended);
    }

    [Fact]
    public void ATruncatedEntryTableDoesNotThrow()
    {
        var data = AppleDouble("", (9, 32));
        data[25] = 200; // says 200 entries, holds one
        Write("._raro", data);
        Assert.True(Find(Scan(), "._raro").Recommended);
    }

    [Fact]
    public void AFileThatMustNotBeOpenedIsListedButNotRecommended()
    {
        var path = Write("._nube.pdf", AppleDouble());
        var opened = new List<string>();
        var result = MacJunkFinder.Scan(new[] { new MacJunkScope("Base", _root) }, false, p => { opened.Add(p); return false; });

        Assert.Equal(new[] { path }, opened);
        Assert.False(Find(result, "._nube.pdf").Recommended);
    }

    [Fact]
    public void WhatTheMacSystemUsesIsNotRecommendedOnTheMac()
    {
        Write(".DS_Store");
        Write(".Spotlight-V100/x");
        Write(".fseventsd/x");

        Assert.All(Scan(forMac: false).Items, i => Assert.True(i.Recommended, i.Name));
        Assert.All(Scan(forMac: true).Items, i => Assert.False(i.Recommended, i.Name));
    }

    [Fact]
    public void FoldersThatMayHoldRealDataAreNeverRecommended()
    {
        Write(".Trashes/501/borrado.pdf");
        Write(".AppleDouble/x");

        Assert.All(Scan(forMac: false).Items, i => Assert.False(i.Recommended, i.Name));
        Assert.All(Scan(forMac: true).Items, i => Assert.False(i.Recommended, i.Name));
    }

    [Fact]
    public void ZipLeftoversDependOnWhatTheyHold()
    {
        Write("limpio/__MACOSX/._a.pdf", AppleDouble());
        Write("limpio/__MACOSX/sub/.DS_Store");
        Write("sucio/__MACOSX/._a.pdf", AppleDouble());
        Write("sucio/__MACOSX/factura.pdf");

        foreach (var mac in new[] { false, true })
        {
            var items = Scan(mac).Items;
            Assert.True(items.Single(i => i.FullPath.Contains("limpio")).Recommended);
            Assert.False(items.Single(i => i.FullPath.Contains("sucio")).Recommended);
        }
    }

    [Fact]
    public void AFolderIsListedAsAWholeWithItsSizeAndNothingInsideIt()
    {
        Write("__MACOSX/._a", new byte[10]);
        Write("__MACOSX/sub/._b", new byte[20]);

        var item = Assert.Single(Scan().Items);
        Assert.True(item.IsFolder);
        Assert.Equal(2, item.FileCount);
        Assert.Equal(30, item.Size);
    }

    [Fact]
    public void DoesNotGoIntoPackagesOrOtherToolsFolders()
    {
        foreach (var folder in new[] { "Biblioteca.dtBase2", "Editor.app", "Fotos.photoslibrary", ".git", ".SynologyWorkingDirectory", "@eaDir", "#recycle" })
            Write(folder + "/sub/.DS_Store");

        Assert.Empty(Scan().Items);
    }

    [Fact]
    public void FindsHiddenAndSystemFiles()
    {
        var path = Write(".DS_Store");
        File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System);
        Assert.Single(Scan().Items);
    }

    [Fact]
    public void DoesNotFollowLinks()
    {
        var outside = Path.Combine(_root, "..", "scrinium-macjunk-fuera-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllBytes(Path.Combine(outside, ".DS_Store"), new byte[1]);
            var inner = Path.Combine(_root, "base");
            Directory.CreateDirectory(inner);
            try { Directory.CreateSymbolicLink(Path.Combine(inner, "enlace"), outside); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // creating links needs a privilege on Windows
            try
            {
                Assert.Empty(MacJunkFinder.Scan(new[] { new MacJunkScope("Base", inner) }, false).Items);
                Assert.Null(MacJunkFinder.Inspect(new MacJunkScope("Base", inner), Path.Combine(inner, "enlace", ".DS_Store"), false));
            }
            finally { Directory.Delete(Path.Combine(inner, "enlace")); }
        }
        finally { Directory.Delete(outside, true); }
    }

    [Fact]
    public void ABaseInsideAnotherIsNotListedTwice()
    {
        Write("dentro/.DS_Store");
        var result = MacJunkFinder.Scan(new[] { new MacJunkScope("Fuera", _root), new MacJunkScope("Dentro", Path.Combine(_root, "dentro")) }, false);
        Assert.Single(result.Items);
    }

    [Fact]
    public void AMissingBaseIsReportedAndTheRestStillScanned()
    {
        Write(".DS_Store");
        var result = MacJunkFinder.Scan(new[] { new MacJunkScope("Perdida", Path.Combine(_root, "no-existe")), new MacJunkScope("Base", _root) }, false);
        Assert.Single(result.Items);
        Assert.Contains(result.Problems, p => p.StartsWith("Perdida"));
    }

    [Fact]
    public void ScanCanBeCancelled()
    {
        Write(".DS_Store");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => MacJunkFinder.Scan(new[] { new MacJunkScope("Base", _root) }, false, ct: cancelled.Token));
    }

    [Fact]
    public void InspectAcceptsJunkAndRefusesEverythingElse()
    {
        var scope = new MacJunkScope("Base", _root);
        var junk = Write("a/.DS_Store");
        var real = Write("a/factura.pdf");
        Write("__MACOSX/._a", AppleDouble());
        var insideGit = Write(".git/.DS_Store");

        Assert.NotNull(MacJunkFinder.Inspect(scope, junk, false));
        Assert.Null(MacJunkFinder.Inspect(scope, real, false));
        Assert.Null(MacJunkFinder.Inspect(scope, insideGit, false));
        Assert.Null(MacJunkFinder.Inspect(scope, Path.Combine(_root, "__MACOSX", "._a"), false)); // only as part of its folder
        Assert.NotNull(MacJunkFinder.Inspect(scope, Path.Combine(_root, "__MACOSX"), false));
        Assert.Null(MacJunkFinder.Inspect(scope, _root, false));
        Assert.Null(MacJunkFinder.Inspect(new MacJunkScope("Otra", Path.Combine(_root, "a", "sub")), junk, false));
        Assert.Null(MacJunkFinder.Inspect(scope, Path.Combine(_root, "no-existe", ".DS_Store"), false));
    }

    [Fact]
    public async Task TrashSendsWhatIsUnchangedAndSkipsWhatChanged()
    {
        var same = Write(".DS_Store");
        var changed = Write("a/.DS_Store");
        Write("__MACOSX/._a", AppleDouble());
        var items = Scan().Items;
        File.WriteAllBytes(changed, new byte[99]);
        Write("__MACOSX/factura.pdf");

        var sent = new List<string>();
        var result = await MacJunkFinder.TrashAsync(items, item => { sent.Add(item.FullPath); return Task.FromResult(true); });

        Assert.Equal(new[] { same }, sent);
        Assert.Single(result.Removed);
        Assert.Equal(2, result.Problems.Count);
    }

    [Fact]
    public async Task TrashCountsWhatIsAlreadyGoneAndReportsFailures()
    {
        var gone = Write("a/.DS_Store");
        Write("b/.DS_Store");
        var items = Scan().Items;
        File.Delete(gone);

        var result = await MacJunkFinder.TrashAsync(items, _ => throw new IOException("sin permiso"));

        Assert.Equal(gone, Assert.Single(result.Removed).FullPath);
        Assert.Contains("sin permiso", Assert.Single(result.Problems));
    }

    [Fact]
    public void RelativeAndFolderAreInsideTheBase()
    {
        Write("a/b/.DS_Store");
        var item = Assert.Single(Scan().Items);
        Assert.Equal(Path.Combine("a", "b", ".DS_Store"), item.Relative);
        Assert.Equal(Path.Combine("a", "b"), item.Folder);
    }
}
