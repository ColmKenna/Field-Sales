using FieldSales.Ordering.Contracts;
using FieldSales.Web.Pages.HeadOffice.Orders;

namespace FieldSales.Web.Tests;

// WI-071 (T-7.2.2): how long an order has been held, as H-06 reads it. WI-072 (T-7.3.1): what has gone of a line, as H-02 reads it.
// WI-080 (T-8.4.1): a line removed at acceptance, as H-02 reads it.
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
    [Fact] // WI-080 D6
    public void Should_SayTheLineWasNotSuppliedAndWhy_When_ALineWasRemovedAtAcceptance() =>
        Assert.Equal("Not supplied — no longer available. Removed automatically.", OrderDisplay.NotSupplied("no longer available"));

    [Fact] // S2 and S3
    public void Should_StackDespatchesWithMiddleDots_When_ALineWasSentTwice()
    {
        OrderLineSent oct12 = new(new DateOnly(2026, 10, 12), 24), oct19 = new(new DateOnly(2026, 10, 19), 12);

        Assert.Equal("36 outstanding", OrderDisplay.Despatched([], 36));
        Assert.Equal("24 sent 12 Oct, 12 outstanding", OrderDisplay.Despatched([oct12], 12));
        Assert.Equal("24 sent 12 Oct · 12 sent 19 Oct", OrderDisplay.Despatched([oct12, oct19], 0));
        Assert.Equal("2.5 sent 12 Oct, 1.5 outstanding", OrderDisplay.Despatched([oct12 with { Quantity = 2.5m }], 1.5m));
    }

    [Theory] // Q1
    [InlineData(OrderViewContract.NotSent, "Accepted")]
    [InlineData(OrderViewContract.PartlySent, "Accepted — partly sent")]
    [InlineData(OrderViewContract.AllSent, "Accepted — all sent")]
    public void Should_SayHowMuchHasGone_When_AnAcceptedOrderIsShown(string fulfilment, string expected) =>
        Assert.Equal(expected, OrderDisplay.Fulfilment(fulfilment));
}
