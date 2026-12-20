using FieldSales.Calls.Contracts;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WI-079 (T-8.3.2, REP-US-012 S7, S8, S11, S19) on T-07: agreed scenarios 3–11 for CAN'T ADD on the Low tab.</summary>
public sealed partial class TabletSessionScreenTests
{
    private static ProductSearchResult CoughSyrup => new(StockId(2, 26), "P-26", "Autumn Cough Syrup 100ml", Remedies.Name, "Each", 6.50m, Remedies.Id);
    private static ProductSearchResult SunLotion => new(StockId(2, 27), "P-27", "SPF30 Sun Lotion 200ml", Remedies.Name, "Each", 11.20m, Remedies.Id);
    private static ProductSearchResult AftersunGel => new(StockId(2, 28), "P-28", "Aftersun Gel 200ml", Remedies.Name, "Each", 5.60m, Remedies.Id);

    private static ProductSearchResult Unavailable(ProductSearchResult product, ProductAvailabilityState state, DateOnly? expectedBack = null) =>
        product with { Availability = ProductOrderability.Of(new(state, expectedBack)) };

    private static async Task<(Screen Screen, ShopOrders Orders)> OpenLowEntryAsync(CallDraft? draft, TabletOrder? order, Guid? openedFrom,
        ProductSearchResult[] catalogue, TabletCall? saved = null, DateOnly? availabilityAsOf = null)
    {
        Screen screen = new(typeof(NewOrder));
        screen.Tablet.Read = (_, _) => Murphys();
        screen.Tablet.ReadIndex = _ => new ProductSearchIndex("1.8", catalogue);
        screen.Tablet.FindCall = (_, id) => saved is { } call && call.Id == id ? call : null;
        if (availabilityAsOf is { } asOf)
        {
            screen.Tablet.Enter = () => Task.FromResult(new TabletEntry(EntryScreen.Home, "colm", "")
            {
                AvailabilityAsOf = asOf
            });
        }
        if (draft is not null) screen.Tablet.CallDrafts.Keep("colm", 0, MurphysId, draft);
        ShopOrders orders = new(order);
        orders.Wire(screen.Tablet);
        Dictionary<string, object?> route = new() { [nameof(NewOrder.LocationId)] = MurphysId };
        if (order is not null) route[nameof(NewOrder.OrderId)] = (Guid?)order.Id;
        if (openedFrom is not null) route[nameof(NewOrder.CallId)] = openedFrom;
        await screen.Open(route);
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("On this order"));
        return (screen, orders);
    }

    // Scenario 3 (S7, S11).
    [Fact]
    public async Task Should_ShowCantAddWithUnavailableRetiredAndNoQuantityControl_When_ALowItemIsRetired()
    {
        ProductSearchResult retired = Unavailable(CoughSyrup, ProductAvailabilityState.Unavailable);
        CallDraft draft = Recording((retired, "2", true));
        (Screen screen, _) = await OpenLowEntryAsync(draft, null, draft.CallId, [.. OrderCatalogue, retired]);
        await using Screen disposing = screen;

        Assert.Equal("Low (1)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Equal(["Autumn Cough Syrup 100ml: CAN'T ADD"], LowRows(screen));
        Assert.Contains("ⓧ", text);
        Assert.Contains("Unavailable — retired", text);
        Assert.Contains("counted 2", text);
        Assert.False(Labelled(screen, $"Add to order: {retired.Name}"));
        Assert.DoesNotContain("popover-quantity", screen.Renderer.AttributeValues(screen.Id, "id"));
        Assert.DoesNotContain("line-quantity", screen.Renderer.AttributeValues(screen.Id, "id"));
        Assert.DoesNotContain(screen.Renderer.Buttons(screen.Id),
            button => button.Contains("replacement", StringComparison.OrdinalIgnoreCase));
    }

    // Scenario 4 (T-8.3.2 AC 1).
    [Theory]
    [InlineData(true, "Back in stock around 25 Oct")]
    [InlineData(false, "Temporarily out of stock")]
    public async Task Should_ShowCantAddWithExpectedBackOrOutOfStockReason_When_ALowItemIsTemporarilyUnavailable(
        bool dated, string expected)
    {
        ProductSearchResult temporary = Unavailable(SunLotion, ProductAvailabilityState.TemporarilyUnavailable,
            dated ? new DateOnly(2026, 10, 25) : null);
        CallDraft draft = Recording((temporary, "1", true));
        (Screen screen, _) = await OpenLowEntryAsync(draft, null, draft.CallId, [.. OrderCatalogue, temporary]);
        await using Screen disposing = screen;

        Assert.Equal("Low (1)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Equal(["SPF30 Sun Lotion 200ml: CAN'T ADD"], LowRows(screen));
        Assert.Contains("ⓧ", text);
        Assert.Contains(expected, text);
        Assert.False(Labelled(screen, $"Add to order: {temporary.Name}"));
        Assert.DoesNotContain("popover-quantity", screen.Renderer.AttributeValues(screen.Id, "id"));
        Assert.DoesNotContain("line-quantity", screen.Renderer.AttributeValues(screen.Id, "id"));
    }

    // Scenario 5 (BR-NEW-007).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_IncludeAsOfSyncDateOnCantAddReasonOnlyWhenLastSyncWasBeforeToday_When_ViewingTheLowTab(bool stale)
    {
        DateTimeOffset synced = new(2026, 9, 21, 7, 42, 0, TimeSpan.Zero);
        DateOnly? asOf = TabletAvailability.AsOf(synced, synced.AddDays(stale ? 1 : 0));
        ProductSearchResult temporary = Unavailable(SunLotion, ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 10, 25));
        CallDraft draft = Recording((temporary, "1", true));
        (Screen screen, _) = await OpenLowEntryAsync(draft, null, draft.CallId, [.. OrderCatalogue, temporary], availabilityAsOf: asOf);
        await using Screen disposing = screen;

        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        if (stale)
        {
            Assert.Contains("Back in stock around 25 Oct (as of Mon 21 Sep)", text);
        }
        else
        {
            Assert.Contains("Back in stock around 25 Oct", text);
            Assert.DoesNotContain("as of", text);
        }
    }

    // Scenario 6 (US-012 S8).
    [Fact]
    public async Task Should_CountOnlyNotAddedAndCantAddItemsInTheLowTabLabel_When_ItemsAreNotAddedCantAddAddedAndRemoved()
    {
        ProductSearchResult retired = Unavailable(Plasters, ProductAvailabilityState.Unavailable);
        CallDraft draft = Recording((ColdFlu, "3", true), (Lozenges, "1", true), (Sudocrem125, "0", true), (retired, "2", true))
            .TakeOff([Sudocrem125.Id]);
        (Screen screen, _) = await OpenLowEntryAsync(draft, ShopOrders.Holding(draft.CallId, (ColdFlu, 24m)), draft.CallId,
            [ColdFlu, Lozenges, Sudocrem125, retired, Tea]);
        await using Screen disposing = screen;

        Assert.Equal("Low (2)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        Assert.Equal([
            "Cold & Flu Relief 16s: ADDED - 24",
            "Throat Lozenges 36s: not added",
            "Sudocrem 125g: REMOVED",
            "Plasters 20s: CAN'T ADD"
        ], LowRows(screen));
    }

    // Scenario 7 (saved Call after sync).
    [Fact]
    public async Task Should_ShowCantAddAndCountItInTheTabLabel_When_AnOrderLinkedToASavedCallIsOpenedAfterSyncMarksALowProductUnavailable()
    {
        Guid callId = Guid.NewGuid();
        TabletCall saved = new(CallContract.Schema, 1, callId, MurphysId, "colm", new(2026, 9, 22), DateTimeOffset.UnixEpoch,
            CallChannel.InPerson, new("1.7", DateTimeOffset.UnixEpoch), null,
            [new(ColdFlu.Id, ColdFlu.Code, ColdFlu.Name, "Each", 3m, Low: true),
             new(Lozenges.Id, Lozenges.Code, Lozenges.Name, "Each", 1m, Low: true)]);
        ProductSearchResult retiredLozenges = Unavailable(Lozenges, ProductAvailabilityState.Unavailable);
        (Screen screen, _) = await OpenLowEntryAsync(null, ShopOrders.Holding(callId, (ColdFlu, 24m)), null,
            [ColdFlu, retiredLozenges, Sudocrem125, Plasters, Tea], saved);
        await using Screen disposing = screen;

        Assert.Equal("Low (1)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Equal(["Cold & Flu Relief 16s: ADDED - 24", "Throat Lozenges 36s: CAN'T ADD"], LowRows(screen));
        Assert.Contains("Unavailable — retired", text);
        Assert.False(Labelled(screen, $"Add to order: {Lozenges.Name}"));
    }

    // Scenario 8 (US-012 S19).
    [Fact]
    public async Task Should_ListOrderableAndUnorderableCarriedGapsAsNotAddedAndCantAdd_When_OrderHasNoCall()
    {
        ProductSearchResult aftersun = Unavailable(AftersunGel, ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 10, 25));
        ProductSearchIndex index = new("1.8", [.. OrderCatalogue, NappyWipes, aftersun]);
        Screen screen = new(typeof(NewOrder));
        screen.Tablet.Read = (_, _) => Shop("Carey's");
        screen.Tablet.ReadIndex = _ => index;
        screen.Tablet.FindCarried = (_, shop, onScreen) => CarriedGaps.Of(shop, onScreen,
            new LastCallGaps(LastCallId, new(2026, 9, 15), [NappyWipes.Id, Sudocrem125.Id, aftersun.Id]),
            SnapshotBuilt, [], [OrderedOn(new(2026, 9, 18), Sudocrem125)], index);
        new ShopOrders(null).Wire(screen.Tablet);
        await screen.Open(new() { [nameof(NewOrder.LocationId)] = MurphysId });
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("On this order"));
        await using Screen disposing = screen;

        Assert.Equal("Low (2)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("No stock check with this order.", text);
        Assert.Contains("Still open from your call at Carey's - Tue 15 Sep", text);
        Assert.Contains("marked Low 15 Sep", text);
        Assert.Contains("Back in stock around 25 Oct", text);
        Assert.Equal(["Nappy Wipes 64s: not added", "Aftersun Gel 200ml: CAN'T ADD"], LowRows(screen));
        Assert.True(Labelled(screen, $"Add to order: {NappyWipes.Name}"));
        Assert.False(Labelled(screen, $"Add to order: {aftersun.Name}"));
    }

    // Scenario 9 (T-8.3.2 AC 4).
    [Fact]
    public async Task Should_ReturnLowItemAndCarriedGapToNotAddedWithAddAction_When_NextSyncMakesTheProductOrderableAgain()
    {
        ProductSearchResult[] unavailableCatalogue = [.. OrderCatalogue, Unavailable(CoughSyrup, ProductAvailabilityState.Unavailable)];
        ProductSearchResult[] restoredCatalogue = [.. OrderCatalogue, CoughSyrup];
        ProductSearchResult[] currentCatalogue = unavailableCatalogue;

        CallDraft draft = Recording((CoughSyrup, "2", true));
        Screen callScreen = new(typeof(NewOrder));
        callScreen.Tablet.Read = (_, _) => Murphys();
        callScreen.Tablet.ReadIndex = _ => new ProductSearchIndex("1.8", currentCatalogue);
        callScreen.Tablet.CallDrafts.Keep("colm", 0, MurphysId, draft);
        new ShopOrders(null).Wire(callScreen.Tablet);
        await callScreen.Open(new() { [nameof(NewOrder.LocationId)] = MurphysId, [nameof(NewOrder.CallId)] = (Guid?)draft.CallId });
        await callScreen.Until(() => callScreen.Renderer.Text(callScreen.Id).Contains("On this order"));
        await using (callScreen)
        {
            await OpenLowTabAsync(callScreen);
            Assert.Equal(["Autumn Cough Syrup 100ml: CAN'T ADD"], LowRows(callScreen));
            Assert.False(Labelled(callScreen, $"Add to order: {CoughSyrup.Name}"));

            currentCatalogue = restoredCatalogue;
            await callScreen.Rebuild();
            await callScreen.Until(() => callScreen.Renderer.Text(callScreen.Id).Contains("On this order"));
            await OpenLowTabAsync(callScreen);

            Assert.Equal("Low (1)", LowTabLabel(callScreen));
            Assert.Equal(["Autumn Cough Syrup 100ml: not added"], LowRows(callScreen));
            Assert.True(Labelled(callScreen, $"Add to order: {CoughSyrup.Name}"));
        }

        ProductSearchIndex gapIndex = new("1.8-a", [.. OrderCatalogue, Unavailable(AftersunGel, ProductAvailabilityState.TemporarilyUnavailable)]);
        Screen gapScreen = new(typeof(NewOrder));
        gapScreen.Tablet.Read = (_, _) => Murphys();
        gapScreen.Tablet.ReadIndex = _ => gapIndex;
        gapScreen.Tablet.FindCarried = (_, shop, onScreen) => CarriedGaps.Of(shop, onScreen,
            new LastCallGaps(LastCallId, new(2026, 9, 15), [AftersunGel.Id]), SnapshotBuilt, [], [], gapIndex);
        new ShopOrders(null).Wire(gapScreen.Tablet);
        await gapScreen.Open(new() { [nameof(NewOrder.LocationId)] = MurphysId });
        await gapScreen.Until(() => gapScreen.Renderer.Text(gapScreen.Id).Contains("On this order"));
        await using (gapScreen)
        {
            await OpenLowTabAsync(gapScreen);
            Assert.Equal(["Aftersun Gel 200ml: CAN'T ADD"], LowRows(gapScreen));
            Assert.False(Labelled(gapScreen, $"Add to order: {AftersunGel.Name}"));

            gapIndex = new("1.8-b", [.. OrderCatalogue, AftersunGel]);
            await gapScreen.Rebuild();
            await gapScreen.Until(() => gapScreen.Renderer.Text(gapScreen.Id).Contains("On this order"));
            await OpenLowTabAsync(gapScreen);

            Assert.Equal("Low (1)", LowTabLabel(gapScreen));
            Assert.Equal(["Aftersun Gel 200ml: not added"], LowRows(gapScreen));
            Assert.True(Labelled(gapScreen, $"Add to order: {AftersunGel.Name}"));
        }
    }

    // Scenario 10 (D2.1).
    [Fact]
    public async Task Should_KeepItemAsAddedWithCapturedNoticeAndNotCountIt_When_PreSyncOrderLineProductBecomesUnavailable()
    {
        ProductSearchResult retired = Unavailable(ColdFlu, ProductAvailabilityState.Unavailable);
        CallDraft draft = Recording((ColdFlu, "3", true));
        (Screen screen, _) = await OpenLowEntryAsync(draft, ShopOrders.Holding(draft.CallId, (ColdFlu, 24m)), draft.CallId,
            [retired, Lozenges, Sudocrem125, Plasters, Tea]);
        await using Screen disposing = screen;

        Assert.Equal("Low (0)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Equal(["Cold & Flu Relief 16s: ADDED - 24"], LowRows(screen));
        Assert.Contains("Unavailable since you added it — will still be sent", text);
        Assert.False(Labelled(screen, $"Add to order: {ColdFlu.Name}"));
    }

    // Scenario 11 (D2.2).
    [Fact]
    public async Task Should_ShowCantAddWithoutAddAction_When_PreSyncCapturedLineForNowUnavailableLowProductIsRemovedFromTheOrder()
    {
        ProductSearchResult retired = Unavailable(ColdFlu, ProductAvailabilityState.Unavailable);
        CallDraft draft = Recording((ColdFlu, "3", true));
        TabletOrder order = ShopOrders.Holding(draft.CallId, (ColdFlu, 24m), (Plasters, 2m));
        (Screen screen, ShopOrders orders) = await OpenLowEntryAsync(draft, order, draft.CallId,
            [retired, Lozenges, Sudocrem125, Plasters, Tea]);
        await using Screen disposing = screen;

        await screen.ClickLabelled($"Remove {ColdFlu.Name}");
        await screen.Until(() => orders.Removals.Count == 1 && !screen.Renderer.Text(screen.Id).Contains("2 lines"));
        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Equal("Low (1)", LowTabLabel(screen));
        Assert.Equal(["Cold & Flu Relief 16s: CAN'T ADD"], LowRows(screen));
        Assert.Contains("Unavailable — retired", text);
        Assert.DoesNotContain("you took this off the order", text);
        Assert.False(Labelled(screen, $"Add to order: {ColdFlu.Name}"));
    }
}
