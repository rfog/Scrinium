using Scrinium.Feeds;
using Scrinium.Search;
using Xunit;

public sealed class ArticleFileNameTests
{
    static readonly DateTime Noon = new(2026, 3, 5, 12, 0, 0);

    static FeedEntry Entry(string title) =>
        new("id", title, "https://example.com/", new DateTimeOffset(Noon, TimeZoneInfo.Local.GetUtcOffset(Noon)), "", "", "Fuente");

    [Fact]
    public void TheTitleComesFirstAndTheDateLast() =>
        Assert.Equal("Un artículo - 2026-03-05", ArticleHtmlBuilder.SuggestFileName(Entry("Un artículo")));

    [Fact]
    public void ALongTitleNeverLosesTheDate()
    {
        var name = FileNames.Sanitize(ArticleHtmlBuilder.SuggestFileName(Entry(new string('a', 300))));
        Assert.StartsWith("aaa", name);
        Assert.EndsWith(" - 2026-03-05", name);
    }

    [Fact]
    public void WithoutATitleTheDateIsTheName() =>
        Assert.Equal("2026-03-05", ArticleHtmlBuilder.SuggestFileName(Entry("  ")));
}
