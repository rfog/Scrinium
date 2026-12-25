using Scrinium.Core;
using Xunit;

namespace Scrinium.Core.Tests;

public sealed class OcrTests
{
    [Fact]
    public void NormalizeKeepsValidDistinctKeysUpToTheLimit()
    {
        Assert.Equal(new[] { "es", "de", "fr" }, OcrLanguages.Normalize(new[] { "ES", "xx", "de", "es", "fr", "it" }));
    }

    [Fact]
    public void EffectiveFallsBackToTheOldFlags()
    {
        Assert.Equal(new[] { "es", "fr" }, OcrLanguages.Effective(null, true, false, true));
        Assert.Equal(new[] { "nl" }, OcrLanguages.Effective(new[] { "nl" }, true, true, true));
    }

    [Fact]
    public void ChangedSourceIsRefused()
    {
        OcrCachePolicy.EnsureSourcesUnchanged(new[] { "/a.pdf" }, new[] { "h1" }, new[] { "h1" });
        Assert.Throws<IOException>(() => OcrCachePolicy.EnsureSourcesUnchanged(new[] { "/a.pdf" }, new[] { "h1" }, new[] { "h2" }));
    }
}
