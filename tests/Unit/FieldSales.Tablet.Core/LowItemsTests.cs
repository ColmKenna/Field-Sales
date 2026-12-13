using FieldSales.Calls.Contracts;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Unit")]
public sealed class LowItemsTests
{
    private static CallStockEntry StockEntry(int suffix, string name, decimal? count, bool low) =>
        new(new($"00000000-0000-0000-0000-00000000000{suffix}"), $"P-0{suffix}", name, "Each", count, low);

    private static ProductSearchResult ProductFor(CallStockEntry entry, ProductAvailabilityState state = ProductAvailabilityState.Active,
        DateOnly? expectedBack = null) =>
        new(entry.ProductId, entry.ProductCode, entry.ProductName, "Remedies", entry.Unit, 3.00m)
        {
            Availability = ProductOrderability.Of(new(state, expectedBack))
        };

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

    [Fact]
    public void Should_DeriveCantAddAndCountItInOutstanding_When_LowProductsAreUnorderable()
    {
        CallStockEntry retired = StockEntry(1, "Autumn Cough Syrup 100ml", 1m, low: true);
        CallStockEntry temporary = StockEntry(2, "SPF30 Sun Lotion 200ml", 2m, low: true);
        CallStockEntry orderable = StockEntry(3, "Throat Lozenges 36s", null, low: true);
        CallStockEntry missingFromIndex = StockEntry(4, "Restricted Balm", 1m, low: true);
        ProductSearchIndex index = new("1.8", [
            ProductFor(retired, ProductAvailabilityState.Unavailable),
            ProductFor(temporary, ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 10, 25)),
            ProductFor(orderable)
        ]);

        LowList list = LowItems.Of([retired, temporary, orderable, missingFromIndex], null, [], index);

        Assert.Equal(4, list.Outstanding);
        Assert.Equal((LowItemState.CantAdd, "CAN'T ADD", false, "counted 1"),
            (list.Items[0].State, list.Items[0].StateText, list.Items[0].CanAdd, list.Items[0].Detail));
        Assert.Equal((LowItemState.CantAdd, "CAN'T ADD", false, "counted 2"),
            (list.Items[1].State, list.Items[1].StateText, list.Items[1].CanAdd, list.Items[1].Detail));
        Assert.Equal((LowItemState.NotAdded, "not added", true),
            (list.Items[2].State, list.Items[2].StateText, list.Items[2].CanAdd));
        Assert.Equal((LowItemState.NotAdded, "not added", true),
            (list.Items[3].State, list.Items[3].StateText, list.Items[3].CanAdd));
    }

    [Fact]
    public void Should_KeepPreSyncOrderLineAsAddedAndMoveRemovedUnorderableLineToCantAdd_When_IndexMarksProductUnavailable()
    {
        CallStockEntry captured = StockEntry(1, "Cold & Flu Relief 16s", 2m, low: true);
        CallStockEntry removed = StockEntry(2, "Sudocrem 125g", 1m, low: true);
        ProductSearchIndex index = new("1.8", [
            ProductFor(captured, ProductAvailabilityState.Unavailable),
            ProductFor(removed, ProductAvailabilityState.Unavailable)
        ]);
        TabletOrder order = OrderWithLines(Guid.NewGuid(), (captured, 24m));

        LowList list = LowItems.Of([captured, removed], order, [removed.ProductId], index);

        Assert.Equal(1, list.Outstanding);
        Assert.Equal((LowItemState.Added, "ADDED - 24", false), (list.Items[0].State, list.Items[0].StateText, list.Items[0].CanAdd));
        Assert.Equal((LowItemState.CantAdd, "CAN'T ADD", false, "counted 1"),
            (list.Items[1].State, list.Items[1].StateText, list.Items[1].CanAdd, list.Items[1].Detail));
    }

    [Fact]
    public void Should_DeriveCantAddForCarriedGapsAndReturnToNotAdded_When_NextSyncRestoresAvailability()
    {
        CallStockEntry gap = StockEntry(1, "Aftersun Gel 200ml", null, low: true);
        CarriedLow carried = new(Guid.NewGuid(), new DateOnly(2026, 9, 15), [gap]);
        ProductSearchIndex unavailable = new("1.8-a", [ProductFor(gap, ProductAvailabilityState.TemporarilyUnavailable)]);
        ProductSearchIndex active = new("1.8-b", [ProductFor(gap, ProductAvailabilityState.Active)]);

        LowList blocked = LowItems.Carried(carried, null, unavailable);
        LowList restored = LowItems.Carried(carried, null, active);

        Assert.Equal((1, LowItemState.CantAdd, "CAN'T ADD", false, "marked Low 15 Sep"),
            (blocked.Outstanding, blocked.Items[0].State, blocked.Items[0].StateText, blocked.Items[0].CanAdd, blocked.Items[0].Detail));
        Assert.Equal((1, LowItemState.NotAdded, "not added", true, "marked Low 15 Sep"),
            (restored.Outstanding, restored.Items[0].State, restored.Items[0].StateText, restored.Items[0].CanAdd, restored.Items[0].Detail));
    }

    [Fact]
    public void Should_DeriveCantAddFromCallDraftUsingActiveIndexOrRowAvailability_When_IndexProvidedOrOmitted()
    {
        CallStockEntry entry = StockEntry(1, "Autumn Cough Syrup 100ml", 1m, low: true);
        ProductSearchResult activeRow = ProductFor(entry, ProductAvailabilityState.Active);
        ProductSearchResult retiredRow = ProductFor(entry, ProductAvailabilityState.Unavailable);
        CallDraft draft = new(Guid.NewGuid(), CallChannel.InPerson, "", false, [new StockLine(activeRow, SuggestionSources.LastVisit, "1", true)]);
        ProductSearchIndex syncedUnavailable = new("1.8-b", [retiredRow]);
        ProductSearchIndex syncedActive = new("1.8-c", [activeRow]);

        LowList withoutIndex = draft.Low(null);
        LowList withUnavailableIndex = draft.Low(null, syncedUnavailable);
        LowList withRestoredIndex = new CallDraft(draft.CallId, CallChannel.InPerson, "", false,
            [new StockLine(retiredRow, SuggestionSources.LastVisit, "1", true)]).Low(null, syncedActive);

        Assert.Equal(LowItemState.NotAdded, withoutIndex.Items.Single().State);
        Assert.Equal(LowItemState.CantAdd, withUnavailableIndex.Items.Single().State);
        Assert.Equal(LowItemState.NotAdded, withRestoredIndex.Items.Single().State);
    }
}
