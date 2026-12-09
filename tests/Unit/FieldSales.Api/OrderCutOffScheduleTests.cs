using FieldSales.Api.Ordering;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 3: the next cut-off after an instant, from the agreed scenario matrix (S1-S7). Times are
// Dublin local unless written as UTC; Dublin is UTC+0 in December and UTC+1 in July.
[Trait("Category", "Unit")]
public sealed class OrderCutOffScheduleTests
{
    private static readonly TimeZoneInfo Dublin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");
    private static readonly OrderCutOffSchedule Company = Schedule(
        (DayOfWeek.Monday, 16, 0), (DayOfWeek.Tuesday, 16, 0), (DayOfWeek.Wednesday, 16, 0), (DayOfWeek.Thursday, 16, 0),
        (DayOfWeek.Friday, 13, 0));

    [Theory] // S1
    [InlineData("2026-12-10T15:59:00Z", "2026-12-10T16:00:00Z")]
    [InlineData("2026-12-10T16:00:00Z", "2026-12-11T13:00:00Z")]
    [InlineData("2026-12-10T16:01:00Z", "2026-12-11T13:00:00Z")]
    public void Should_WaitForTheNextCutOff_When_ReceivedAroundThursdaysCutOff(string received, string due) =>
        Assert.Equal(Utc(due), Company.NextAfter(Utc(received)));

    [Theory] // S2
    [InlineData("2026-12-11T13:01:00Z")]
    [InlineData("2026-12-12T00:00:00Z")]
    [InlineData("2026-12-12T12:00:00Z")]
    public void Should_WaitForMondaysCutOff_When_ReceivedAfterFridaysCutOffOrOnSaturday(string received) =>
        Assert.Equal(Utc("2026-12-14T16:00:00Z"), Company.NextAfter(Utc(received)));

    [Fact] // S3
    public void Should_ReadTheCutOffInDublinTime_When_IrishSummerTimeApplies() =>
        Assert.Equal(Utc("2026-07-09T15:00:00Z"), Company.NextAfter(new DateTimeOffset(2026, 7, 9, 15, 59, 0, TimeSpan.FromHours(1))));

    [Theory] // S4: spring, 01:00-02:00 is skipped on 29 Mar 2026
    [InlineData("2026-03-28T12:00:00Z", "2026-03-29T01:00:00Z")]
    [InlineData("2026-03-29T00:59:00Z", "2026-03-29T01:00:00Z")]
    [InlineData("2026-03-29T01:00:00Z", "2026-04-05T00:30:00Z")]
    public void Should_UseTheFirstValidTimeAfterTheGap_When_TheCutOffFallsInTheSpringClockChange(string received, string due) =>
        Assert.Equal(Utc(due), SundayAtHalfOne.NextAfter(Utc(received)));

    [Theory] // S4: autumn, 01:00-02:00 happens twice on 25 Oct 2026; only the second 01:30 (01:30 UTC) is the cut-off
    [InlineData("2026-10-24T12:00:00Z", "2026-10-25T01:30:00Z")]
    [InlineData("2026-10-25T00:30:00Z", "2026-10-25T01:30:00Z")]
    [InlineData("2026-10-25T01:29:00Z", "2026-10-25T01:30:00Z")]
    [InlineData("2026-10-25T01:30:00Z", "2026-11-01T01:30:00Z")]
    public void Should_UseTheLaterOccurrence_When_TheCutOffFallsInTheAutumnClockChange(string received, string due) =>
        Assert.Equal(Utc(due), SundayAtHalfOne.NextAfter(Utc(received)));

    [Fact] // S5: each receipt is assigned from the schedule in force when it arrives
    public void Should_FollowTheChangedTime_When_ThursdaysCutOffMovesToFive()
    {
        OrderCutOffSchedule changed = Schedule((DayOfWeek.Thursday, 17, 0), (DayOfWeek.Friday, 13, 0));

        Assert.Equal((Utc("2026-12-10T16:00:00Z"), Utc("2026-12-10T17:00:00Z")),
            (Company.NextAfter(Utc("2026-12-10T12:00:00Z")), changed.NextAfter(Utc("2026-12-10T12:00:00Z"))));
    }

    [Theory] // S6 (received after the missed cut-off) and S7 (activation at 16:20 assigns the backlog to Friday)
    [InlineData("2026-12-10T16:05:00Z")]
    [InlineData("2026-12-10T16:20:00Z")]
    public void Should_WaitForFriday_When_TheInstantIsAfterThursdaysCutOff(string instant) =>
        Assert.Equal(Utc("2026-12-11T13:00:00Z"), Company.NextAfter(Utc(instant)));

    [Fact]
    public void Should_WaitAWeek_When_TheOnlyCutOffHasJustPassed() =>
        Assert.Equal(Utc("2026-12-17T16:00:00Z"), Schedule((DayOfWeek.Thursday, 16, 0)).NextAfter(Utc("2026-12-10T16:00:00Z")));

    [Fact]
    public void Should_ReturnUtc_When_TheInstantCarriesAnotherOffset() =>
        Assert.Equal(TimeSpan.Zero, Company.NextAfter(new DateTimeOffset(2026, 7, 9, 10, 0, 0, TimeSpan.FromHours(-5))).Offset);

    private static readonly OrderCutOffSchedule SundayAtHalfOne = Schedule((DayOfWeek.Sunday, 1, 30));

    private static OrderCutOffSchedule Schedule(params (DayOfWeek Day, int Hour, int Minute)[] days) =>
        new(Dublin, days.ToDictionary(day => day.Day, day => new TimeOnly(day.Hour, day.Minute)));

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
