using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Unit")]
public sealed class LowItemsTests
{
    private static CallStockEntry StockEntry(int suffix, string name, decimal? count, bool low) =>
        new(new($"00000000-0000-0000-0000-00000000000{suffix}"), $"P-0{suffix}", name, "Each", count, low);

    private static TabletOrder OrderWithLines(Guid? callId, params (CallStockEntry Entry, decimal Quantity)[] lines)
    {
        OrderSnapshotRef snapshot = new("1.8", new DateTimeOffset(2026, 9, 22, 7, 42, 0, TimeSpan.Zero));
        Guid shop = Guid.NewGuid();
        return new(OrderContract.Schema, 1, Guid.NewGuid(), OrderState.InProgress, shop, shop, "colm", new(2026, 9, 22), callId, snapshot,
            [.. lines.Select(item => new OrderLine(Guid.NewGuid(), item.Entry.ProductId, item.Entry.ProductCode, item.Entry.ProductName,
                item.Quantity, item.Entry.Unit, new(3.00m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, []), snapshot))]);
    }

    [Fact]
    public void Should_ResolveNotAddedAddedAndRemovedAndCountOnlyNotAdded_When_AllLowProductsAreOrderable()
    {
        CallStockEntry added = StockEntry(1, "Cold & Flu Relief 16s", 3m, low: true);
        CallStockEntry notAdded = StockEntry(2, "Throat Lozenges 36s", null, low: true);
        CallStockEntry removed = StockEntry(3, "Sudocrem 125g", 0m, low: true);
        CallStockEntry notLow = StockEntry(4, "Plasters 20s", 5m, low: false);
        TabletOrder order = OrderWithLines(Guid.NewGuid(), (added, 24m));

        LowList list = LowItems.Of([added, notAdded, removed, notLow], order, [removed.ProductId]);

        Assert.Equal(1, list.Outstanding);
        Assert.Equal(3, list.Items.Count);
        Assert.Equal((added.ProductId, LowItemState.Added, "ADDED - 24", false, "counted 3"),
            (list.Items[0].Entry.ProductId, list.Items[0].State, list.Items[0].StateText, list.Items[0].CanAdd, list.Items[0].Detail));
        Assert.Equal((notAdded.ProductId, LowItemState.NotAdded, "not added", true, "not counted"),
            (list.Items[1].Entry.ProductId, list.Items[1].State, list.Items[1].StateText, list.Items[1].CanAdd, list.Items[1].Detail));
        Assert.Equal((removed.ProductId, LowItemState.Removed, "REMOVED", true, "you took this off the order"),
            (list.Items[2].Entry.ProductId, list.Items[2].State, list.Items[2].StateText, list.Items[2].CanAdd, list.Items[2].Detail));
    }

    [Fact]
    public void Should_CarryGapsWithMarkedLowDateAndNeverMarkThemRemoved_When_CarriedToAnOrderWithNoCall()
    {
        CallStockEntry ordered = StockEntry(1, "Nappy Wipes 64s", null, low: true);
        CallStockEntry open = StockEntry(2, "Throat Lozenges 36s", null, low: true);
        CarriedLow carried = new(Guid.NewGuid(), new DateOnly(2026, 9, 15), [ordered, open]);
        TabletOrder order = OrderWithLines(null, (ordered, 12m));

        LowList list = LowItems.Carried(carried, order);

        Assert.Equal(carried, list.CarriedFrom);
        Assert.Equal(1, list.Outstanding);
        Assert.Equal(2, list.Items.Count);
        Assert.Equal((ordered.ProductId, LowItemState.Added, "ADDED - 12", false),
            (list.Items[0].Entry.ProductId, list.Items[0].State, list.Items[0].StateText, list.Items[0].CanAdd));
        Assert.Equal((open.ProductId, LowItemState.NotAdded, "not added", true, "marked Low 15 Sep"),
            (list.Items[1].Entry.ProductId, list.Items[1].State, list.Items[1].StateText, list.Items[1].CanAdd, list.Items[1].Detail));
    }
}
