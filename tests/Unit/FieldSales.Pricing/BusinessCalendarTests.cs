namespace FieldSales.Pricing.Tests;

[Trait("Category", "Unit")]
public sealed class BusinessCalendarTests
{
    [Theory]
    [InlineData("2026-12-10T23:30:00Z", 2026, 12, 10)]
    [InlineData("2026-07-15T23:30:00Z", 2026, 7, 16)]
    [InlineData("2026-07-15T22:30:00Z", 2026, 7, 15)]
    [InlineData("2026-07-15T19:30:00-04:00", 2026, 7, 16)]
    public void Should_ReturnDublinDate_When_InWinterGmtAndSummerBst(string instant, int year, int month, int day)
    {
        DateTimeOffset now = DateTimeOffset.Parse(instant);

        DateOnly today = BusinessCalendar.Today(now);

        Assert.Equal(new DateOnly(year, month, day), today);
    }

    [Fact]
    public void Should_ClampToBuiltOnDate_When_TabletClockIsSetBack()
    {
        DateOnly today = new(2026, 9, 10);
        DateOnly builtOn = new(2026, 9, 15);

        DateOnly priceDay = BusinessCalendar.PriceDay(today, builtOn);

        Assert.Equal(builtOn, priceDay);
    }

    [Theory]
    [InlineData(2026, 9, 15)]
    [InlineData(2026, 9, 20)]
    public void Should_ReturnToday_When_TodayIsOnOrAfterBuiltOn(int year, int month, int day)
    {
        DateOnly today = new(year, month, day);
        DateOnly builtOn = new(2026, 9, 15);

        DateOnly priceDay = BusinessCalendar.PriceDay(today, builtOn);

        Assert.Equal(today, priceDay);
    }
}
