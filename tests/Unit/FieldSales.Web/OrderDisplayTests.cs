using FieldSales.Web.Pages.HeadOffice.Orders;

namespace FieldSales.Web.Tests;

// WI-071 (T-7.2.2): how long an order has been held, as H-06 reads it.
[Trait("Category", "Unit")]
public sealed class OrderDisplayTests
{
    [Theory]
    [InlineData(51 * 60, "2d 3h")]
    [InlineData(48 * 60 + 59, "2d")]
    [InlineData(24 * 60, "1d")]
    [InlineData(5 * 60 + 40, "5h")]
    [InlineData(60, "1h")]
    [InlineData(35, "35m")]
    [InlineData(0, "1m")]
    public void Should_ReadHowLongTheOrderHasBeenHeld_When_ShownOnH06(int minutes, string expected) =>
        Assert.Equal(expected, OrderDisplay.HeldFor(TimeSpan.FromMinutes(minutes)));
}
