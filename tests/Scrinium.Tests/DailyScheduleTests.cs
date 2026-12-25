using Scrinium.Core.Config;
using Xunit;

public sealed class DailyScheduleTests
{
    static readonly DateTime Morning = new DateTime(2026, 11, 16, 3, 0, 30);

    [Fact]
    public void ItRunsOnceItsHourHasCome() => Assert.True(DailySchedule.Due(true, "03:00", "2026-11-15", Morning));

    [Fact]
    public void NotBeforeItsHour() => Assert.False(DailySchedule.Due(true, "03:00", "2026-11-15", Morning.AddMinutes(-5)));

    [Fact]
    public void NotTwiceADay() => Assert.False(DailySchedule.Due(true, "03:00", "2026-11-16", Morning.AddHours(5)));

    [Fact]
    public void AMissedHourIsCaughtUpThatSameDay() => Assert.True(DailySchedule.Due(true, "03:00", "2026-11-14", Morning.AddHours(8)));

    [Fact]
    public void NotWhenItIsOff() => Assert.False(DailySchedule.Due(false, "03:00", "", Morning));

    [Theory]
    [InlineData("3", "03:00")]
    [InlineData("03:00", "03:00")]
    [InlineData(" 7:45 ", "07:45")]
    [InlineData("23:59", "23:59")]
    public void TimesAreRead(string typed, string kept)
    {
        Assert.True(DailySchedule.TryParseTime(typed, out var at));
        Assert.Equal(kept, DailySchedule.Format(at));
    }

    [Theory]
    [InlineData("")]
    [InlineData("24")]
    [InlineData("25:00")]
    [InlineData("3 de la mañana")]
    [InlineData("-1")]
    public void BadTimesAreRefused(string typed)
    {
        Assert.False(DailySchedule.TryParseTime(typed, out _));
        Assert.False(DailySchedule.Due(true, typed, "", Morning));
    }
}
