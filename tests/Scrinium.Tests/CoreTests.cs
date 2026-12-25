using Scrinium.Core;
using Xunit;

public class PathAliasTests
{
    static readonly Dictionary<string, string> Roots = new(StringComparer.OrdinalIgnoreCase) { ["Nube"] = "/data/nube", ["Docs"] = "/data/nube/docs" };

    [Fact]
    public void ResolveReplacesTheAliasAndKeepsTheRest()
    {
        var resolved = PathAlias.Resolve("{Nube}/Libros/uno.pdf", Roots);
        Assert.Equal(Path.Combine("/data/nube", "Libros", "uno.pdf"), resolved);
    }

    [Fact]
    public void ResolveLeavesUnknownAliasesAndPlainPathsAlone()
    {
        Assert.Equal("{Otra}/x", PathAlias.Resolve("{Otra}/x", Roots));
        Assert.Equal("/tmp/x", PathAlias.Resolve("/tmp/x", Roots));
        Assert.Equal("", PathAlias.Resolve("", Roots));
    }

    [Fact]
    public void MakePortableUsesTheLongestAlias()
    {
        Assert.Equal("{Docs}/a/b.txt", PathAlias.MakePortable("/data/nube/docs/a/b.txt", Roots));
        Assert.Equal("{Nube}/otra/c.txt", PathAlias.MakePortable("/data/nube/otra/c.txt", Roots));
        Assert.Equal("/fuera/d.txt", PathAlias.MakePortable("/fuera/d.txt", Roots));
    }

    [Fact]
    public void MakePortableThenResolveReturnsTheSamePath()
    {
        var original = Path.Combine("/data/nube/docs", "a", "b.txt");
        Assert.Equal(original, PathAlias.Resolve(PathAlias.MakePortable(original, Roots), Roots));
    }
}

public class SizeFormatTests
{
    [Theory]
    [InlineData(0, "1 KB")]
    [InlineData(1536, "1 KB")]
    [InlineData(5 * 1024 * 1024, "5 MB")]
    public void FormatsLikeTheApps(long bytes, string expected) => Assert.Equal(expected, SizeFormat.Format(bytes).Replace(',', '.'));
}

public class SharedMergeTests
{
    static System.Text.Json.Nodes.JsonNode J(string json) => System.Text.Json.Nodes.JsonNode.Parse(json);

    [Fact]
    public void AKeyOnlyThisComputerHasStaysEvenIfUnchangedSinceTheBaseline()
    {
        // The Mac merges key by key; «MacOnly» is not in the file (a Windows rewrite dropped it): it must not vanish
        var merged = SharedMerge.Merge(J("true"), J("true"), null, onDisk: false);
        Assert.NotNull(merged);
        Assert.True((bool)merged);
    }

    [Fact]
    public void AnExplicitJsonNullOnDiskIsKeptWhenNothingChangedHere()
    {
        var merged = SharedMerge.Merge(J("{\"a\":null}"), J("{\"a\":null}"), J("{\"a\":null}"), true);
        Assert.True(((System.Text.Json.Nodes.JsonObject)merged).ContainsKey("a"));
        Assert.Null(merged["a"]);
    }

    [Fact]
    public void AChangeMadeHereWinsAndAChangeMadeElsewhereIsKept()
    {
        var merged = SharedMerge.Merge(J("{\"a\":1,\"b\":1}"), J("{\"a\":2,\"b\":1}"), J("{\"a\":1,\"b\":9}"));
        Assert.Equal(2, (int)merged["a"]);
        Assert.Equal(9, (int)merged["b"]);
    }

    [Fact]
    public void AListChangedHereKeepsTheFieldsOtherPlatformsAddedToItsElements()
    {
        var merged = SharedMerge.Merge(J("{\"l\":[{\"Name\":\"x\"}]}"), J("{\"l\":[{\"Name\":\"x\"},{\"Name\":\"y\"}]}"), J("{\"l\":[{\"Name\":\"x\",\"MacField\":1}]}"));
        var list = (System.Text.Json.Nodes.JsonArray)merged["l"];
        Assert.Equal(2, list.Count);
        Assert.Equal(1, (int)list[0]["MacField"]);
    }
}
