using Scrinium.Core;
using Xunit;

namespace Scrinium.Core.Tests;

public sealed class IndexStorageTests : IDisposable
{
    readonly string _dir = Path.Combine(AppContext.BaseDirectory, "tmp-store-" + Guid.NewGuid().ToString("N"));
    public IndexStorageTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string MakeIndex(string store, string name)
    {
        var folder = Path.Combine(store, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "anaquel-index.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "segments"), "x");
        return folder;
    }

    [Fact]
    public async Task MovesIndexesAndKeepsTheirFiles()
    {
        var from = Path.Combine(_dir, "a"); var to = Path.Combine(_dir, "b");
        MakeIndex(from, "Docs-1"); MakeIndex(from, "Libros-2");
        Directory.CreateDirectory(Path.Combine(from, "otra-carpeta"));
        Assert.Equal(2, await IndexStorage.MoveAsync(from, to, null, default));
        Assert.Equal(2, IndexStorage.IndexFolders(to).Count);
        Assert.Empty(IndexStorage.IndexFolders(from));
        Assert.True(File.Exists(Path.Combine(to, "Docs-1", "segments")));
    }

    [Fact]
    public async Task AnExistingIndexAtTheDestinationStopsTheWholeMove()
    {
        var from = Path.Combine(_dir, "a"); var to = Path.Combine(_dir, "b");
        MakeIndex(from, "Docs-1"); MakeIndex(from, "Libros-2"); MakeIndex(to, "Libros-2");
        await Assert.ThrowsAsync<IOException>(() => IndexStorage.MoveAsync(from, to, null, default));
        Assert.Equal(2, IndexStorage.IndexFolders(from).Count);
        Assert.Single(IndexStorage.IndexFolders(to));
    }

    [Fact]
    public void ValidateRefusesBasesRelativePathsAndNesting()
    {
        var current = Path.Combine(_dir, "idx"); var bases = Path.Combine(_dir, "bases");
        Directory.CreateDirectory(current); Directory.CreateDirectory(bases);
        Assert.NotNull(IndexStorage.Validate("relativa", current, new[] { bases }));
        Assert.NotNull(IndexStorage.Validate(Path.Combine(bases, "x"), current, new[] { bases }));
        Assert.NotNull(IndexStorage.Validate(Path.Combine(current, "dentro"), current, new[] { bases }));
        Assert.Null(IndexStorage.Validate(Path.Combine(_dir, "nuevo"), current, new[] { bases }));
    }

    [Fact]
    public void ValidateNormalizesTheForbiddenRootsBeforeComparing()
    {
        var current = Path.Combine(_dir, "idx"); var bases = Path.Combine(_dir, "bases");
        Directory.CreateDirectory(current); Directory.CreateDirectory(bases);
        var untidy = Path.Combine(bases, "otra", ".."); // the same folder as bases, written another way
        Assert.NotNull(IndexStorage.Validate(Path.Combine(bases, "x"), current, new[] { untidy }));
        if (Path.DirectorySeparatorChar == '\\')
            Assert.NotNull(IndexStorage.Validate(Path.Combine(bases, "x"), current, new[] { bases.Replace('\\', '/') })); // mixed separators
    }
}
