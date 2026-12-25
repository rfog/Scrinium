using Scrinium.Search;
using Scrinium.Search.Extraction;
using Scrinium.Search.Indexing;
using Scrinium.Search.Searching;
using Xunit;

namespace Scrinium.Core.Tests;

public sealed class NameSearchTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("scrinium-names-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void EmojisAndBrokenHalvesDoNotStopTheFolding()
    {
        Assert.Equal("cancion 😀.pdf", TermMatcher.Normalize("Canción 😀.pdf"));
        Assert.Equal("a\ud83db", TermMatcher.Normalize("Á\ud83dB"));
    }

    [Fact]
    public async Task ThePathsOfAnIndexAreReadOnceAndAgainWhenItChanges()
    {
        var root = Directory.CreateDirectory(Path.Combine(_dir, "base")).FullName;
        var index = Path.Combine(_dir, "index");
        File.WriteAllText(Path.Combine(root, "Canción 😀.txt"), "uno");
        File.WriteAllText(Path.Combine(root, "borrado.txt"), "dos");
        var indexer = new FolderIndexer(ExtractorRegistry.CreateDefault());
        var definition = new IndexDefinition { Name = "Base", BaseRoot = root };
        await indexer.UpdateAsync(definition, root, index, false, null, CancellationToken.None);
        var first = DateTimeOffset.UtcNow;
        Assert.Equal(2, IndexPathCache.Get(index, first, CancellationToken.None).Paths.Length);

        File.Delete(Path.Combine(root, "borrado.txt"));
        await indexer.UpdateAsync(definition, root, index, false, null, CancellationToken.None);
        Assert.Same(IndexPathCache.Load(index, first), IndexPathCache.Load(index, first));
        var entry = IndexPathCache.Get(index, first.AddSeconds(1), CancellationToken.None);
        Assert.Equal("cancion 😀.txt", Assert.Single(entry.Folded));
    }
}
