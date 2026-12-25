using Scrinium.Core;
using Xunit;

namespace Scrinium.Core.Tests;

public sealed class FeedCssTests : IDisposable
{
    readonly string _dir = Path.Combine(AppContext.BaseDirectory, "tmp-css-" + Guid.NewGuid().ToString("N"));
    public FeedCssTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static IEnumerable<BuiltInCss> BuiltIns() => new[] { new BuiltInCss("default.css", () => new MemoryStream("body{}"u8.ToArray())) };

    [Fact]
    public void BuiltInIsWrittenOnceAndEditsAreKept()
    {
        var css = new FeedCss(_dir, () => null, BuiltIns);
        Assert.Equal("body{}", css.Load("default.css"));
        File.WriteAllText(Path.Combine(css.LocalFolder, "default.css"), "mine");
        Assert.Equal("mine", css.Load("default.css"));
    }

    [Fact]
    public void CustomSheetsGoToTheSharedFolderAndTheSharedOneWins()
    {
        var shared = Path.Combine(_dir, "shared");
        Directory.CreateDirectory(shared);
        var css = new FeedCss(_dir, () => shared, BuiltIns);
        Directory.CreateDirectory(css.LocalFolder);
        File.WriteAllText(Path.Combine(css.LocalFolder, "mio.css"), "local");
        Assert.Contains("mio.css", css.Files());
        Assert.True(File.Exists(Path.Combine(shared, "css", "mio.css")));
        File.WriteAllText(Path.Combine(shared, "css", "mio.css"), "shared");
        Assert.Equal("shared", css.Load("mio.css"));
    }

    [Fact]
    public void UnsafeNamesAreRefused()
    {
        var css = new FeedCss(_dir, () => null, BuiltIns);
        Assert.Equal("", css.Load("../x.css"));
        Assert.NotNull(css.ValidateName("default"));
        Assert.Null(css.ValidateName("nuevo"));
    }

    [Fact]
    public async Task ExtraLayerIsAppended()
    {
        var css = new FeedCss(_dir, () => null, BuiltIns);
        Directory.CreateDirectory(css.LocalFolder);
        File.WriteAllText(Path.Combine(css.LocalFolder, "x.css"), "p{}");
        var all = await css.LoadAsync("default.css", "x.css");
        Assert.Contains("body{}", all);
        Assert.EndsWith("p{}", all);
    }
}
