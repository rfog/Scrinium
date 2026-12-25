using Scrinium.Feeds;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>The dates of real feeds, which are not always right.</summary>
public sealed class FeedDateTests
{
    [Theory]
    [InlineData("Thu, 01 Oct 2026 10:00:00 GMT", 2026, 10, 1, 10)]
    [InlineData("Fri, 01 Oct 2026 10:00:00 GMT", 2026, 10, 1, 10)]      // 1 Oct 2026 was a Thursday: the weekday is wrong
    [InlineData("Mon, 31 Oct 2026 08:30:00 +0200", 2026, 10, 31, 6)]    // wrong again, with a numeric zone (06:30 UTC)
    [InlineData("2026-10-31T10:00:00Z", 2026, 10, 31, 10)]
    public void ParsesTheDateEvenWithAWrongWeekday(string text, int year, int month, int day, int hourUtc)
    {
        var date = FeedReader.ParseDate(text);
        Assert.NotNull(date);
        var utc = date!.Value.UtcDateTime;
        Assert.Equal(new DateTime(year, month, day, hourUtc, utc.Minute, 0, DateTimeKind.Utc).Date, utc.Date);
        Assert.Equal(hourUtc, utc.Hour);
    }

    [Fact]
    public void GarbageIsNoDate() => Assert.Null(FeedReader.ParseDate("cuando se acabe la tinta"));
}
