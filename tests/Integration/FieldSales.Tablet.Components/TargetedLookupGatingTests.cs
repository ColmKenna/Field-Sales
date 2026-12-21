using FieldSales.Calls.Contracts;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
using FieldSales.Snapshot.Contracts;
using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>Regression tests verifying that read-only saved orders, unassigned in-progress orders, saved calls, and edit-call
/// screens use targeted line-level lookups instead of scanning the full product catalog, while preserving UI parity and reopen
/// behavior.</summary>
public sealed partial class NewOrderComponentTests
{
    private static SnapshotProductLookup LookupOf(string generation, IEnumerable<ProductSearchResult> catalogue,
        IReadOnlyCollection<Guid> requested)
    {
        Dictionary<Guid, ProductSearchResult> byId = catalogue.ToDictionary(p => p.Id);
        Dictionary<Guid, ProductSearchResult> found = [];
        foreach (Guid id in requested)
            if (byId.TryGetValue(id, out ProductSearchResult? product)) found[id] = product;
        return new(generation, found);
    }

    [Theory]
    [InlineData(OrderStanding.Sent)]
    [InlineData(OrderStanding.Sending)]
    [InlineData(OrderStanding.NeedsAttention)]
    public async Task Should_SkipFullCatalogAndPricing_When_OpeningReadOnlySavedOrder(OrderStanding standing)
    {
        ProductSearchResult removed = new(Guid.NewGuid(), "REM-1", "Retired Line Item", "", "Each", 4.50m);
        OrderLine activeLine = LineFor(ColdFlu, 12m);
        OrderLine removedLine = LineFor(removed, 2m);
        SavedOrder saved = new(OrderState.ReadyToSend, activeLine, removedLine)
        {
            Standing = standing,
            SentUtc = standing == OrderStanding.Sent ? new DateTimeOffset(2026, 10, 29, 7, 42, 0, TimeSpan.Zero) : null
        };

        int fullIndexCalls = 0, priceCalls = 0;
        List<Guid[]> lookupCalls = [];
        await using Screen screen = await saved.OpenAsync(configure: tablet =>
        {
            tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
            tablet.ReadPrices = (_, _) => { priceCalls++; throw new InvalidOperationException("Location prices must not run."); };
            tablet.ReadProductsByIds = (_, ids, _) =>
            {
                lookupCalls.Add([.. ids]);
                return LookupOf("g1", [ColdFlu], ids);
            };
            if (standing == OrderStanding.Sent)
            {
                tablet.SentSummary = (_, _) => new("Accepted", null, new Dictionary<Guid, string> { [activeLine.Id] = "Despatched 12" });
            }
        });

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal(0, priceCalls);
        Guid[] queried = Assert.Single(lookupCalls);
        Assert.Equal([activeLine.ProductId, removedLine.ProductId], queried);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains(OrderStore.NoLongerAvailable, text);
        if (standing == OrderStanding.Sent) Assert.Contains("Despatched 12", text);
    }

    [Fact]
    public async Task Should_SkipFullCatalogAndPreserveAvailabilityAndMarker_When_OpeningReadyToSendOrder()
    {
        ProductSearchResult measured = new(Guid.NewGuid(), "OIL-1", "Olive Oil Bulk", "Food > Oils", "Litre", 5.00m,
            QuantityStep: 0.5m, MinimumQuantity: 1m)
        {
            Availability = ProductOrderability.Of(new(ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 11, 5)))
        };
        ProductSearchResult removed = new(Guid.NewGuid(), "OLD-1", "Discontinued Tea", "", "Each", 2.00m);
        OrderLine measuredLine = LineFor(measured, 20m);
        OrderLine removedLine = LineFor(removed, 4m);
        SavedOrder saved = new(OrderState.ReadyToSend, measuredLine, removedLine);

        int fullIndexCalls = 0, priceCalls = 0;
        List<Guid[]> lookupCalls = [];
        await using Screen screen = await saved.OpenAsync(configure: tablet =>
        {
            tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
            tablet.ReadPrices = (_, _) => { priceCalls++; throw new InvalidOperationException("Location prices must not run."); };
            tablet.ReadProductsByIds = (_, ids, _) =>
            {
                lookupCalls.Add([.. ids]);
                return LookupOf("g1", [measured], ids);
            };
            tablet.FindQuantities = (_, _) => new Dictionary<Guid, IReadOnlyList<OrderedQuantity>>
            {
                [measured.Id] = [new(2.2m, "Litre"), new(2.4m, "Litre")]
            };
        });

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal(0, priceCalls);
        Assert.Equal([measured.Id, removed.Id], Assert.Single(lookupCalls));
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains(OrderStore.NoLongerAvailable, text);
        Assert.Contains("Unavailable since you added it — will still be sent", text);
        Assert.Contains("Usually about 2.5 Litre here", text);
    }

    [Fact]
    public async Task Should_ReloadFullCatalogPricesPadAndLowTab_When_ReopeningReadyToSendOrder()
    {
        PadCategory category = new(Guid.NewGuid(), null, "Remedies");
        ProductSearchResult coldFluOnPad = ColdFlu with { CategoryId = category.Id };
        OrderLine line = LineFor(coldFluOnPad, 12m);
        SavedOrder saved = new(OrderState.ReadyToSend, line);
        Guid callId = Guid.NewGuid();

        int fullIndexCalls = 0, priceCalls = 0, carriedCalls = 0;
        await using Screen screen = await saved.OpenAsync(configure: tablet =>
        {
            tablet.ReadIndex = _ => { fullIndexCalls++; return new ProductSearchIndex("g1", [coldFluOnPad, .. Catalogue], [category]); };
            tablet.ReadPrices = (_, _) => { priceCalls++; return LocationPrices.None; };
            tablet.ReadProductsByIds = (_, ids, _) => LookupOf("g1", [coldFluOnPad], ids);
            tablet.FindCarried = (_, _, _) =>
            {
                carriedCalls++;
                return new(callId, new DateOnly(2026, 10, 20),
                    [new CallStockEntry(Catalogue[0].Id, Catalogue[0].Code, Catalogue[0].Name, Catalogue[0].Unit, null, true)]);
            };
        });

        // Initially ReadyToSend: zero full catalog, pricing, or carried-low reads.
        Assert.Equal(0, fullIndexCalls);
        Assert.Equal(0, priceCalls);
        Assert.Equal(0, carriedCalls);

        // Clicking Reopen transitions to InProgress and reloads full editable state.
        await screen.Click("Reopen");
        await screen.Until(() => screen.Renderer.AttributeValues(screen.Id, "id").Contains("product-search"));

        Assert.Equal(1, fullIndexCalls);
        Assert.Equal(1, priceCalls);
        Assert.Equal(1, carriedCalls);
        Assert.Contains("Remedies", screen.Renderer.Text(screen.Id));
        Assert.Contains("Low (1)", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_SkipFullCatalogButKeepBreakPromptsAndMarkers_When_OpeningInProgressOrderAtUnassignedShop()
    {
        OfflineLocationDetail unassigned = new(new SnapshotLocation(ShopId, "Unassigned Pharmacy", Guid.NewGuid(), "Retail",
            new(Guid.NewGuid(), "Bray", "Wicklow"), null, null), false, false);
        ProductSearchResult product = ColdFlu with { Price = 2.20m };
        OrderLine line = LineFor(product, 8m);
        LocationPrices prices = new(new DateOnly(2026, 10, 29), [],
            new Dictionary<Guid, IReadOnlyList<QuantityBreak>> { [product.Id] = [new(10m, 2m)] });
        SavedOrder saved = new(OrderState.InProgress, line);

        int fullIndexCalls = 0, priceCalls = 0;
        bool? includedPrices = null;
        await using Screen screen = await saved.OpenAsync(unassigned, configure: tablet =>
        {
            tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
            tablet.ReadPrices = (_, _) => { priceCalls++; return prices; };
            tablet.ReadProductsByIds = (_, ids, withPrices) =>
            {
                includedPrices = withPrices;
                return LookupOf("g1", [product], ids);
            };
        });

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal(1, priceCalls);
        Assert.True(includedPrices);
        Assert.Contains("2 more for €2.00 each — save €2.00 on 10", LineText(screen, product.Name));
        Assert.DoesNotContain("product-search", screen.Renderer.AttributeValues(screen.Id, "id"));
        Assert.NotEmpty(screen.Renderer.LabelledButton(screen.Id, $"Change {product.Name}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_SkipAllCatalogAndPricingReads_When_SavedOrderIsMissingOrForDifferentShop(bool wrongShop)
    {
        int fullIndexCalls = 0, lookupCalls = 0, priceCalls = 0;
        Guid orderId = Guid.NewGuid();
        TabletOrder otherShopOrder = new(OrderContract.Schema, OrderContract.CurrentVersion, orderId, OrderState.InProgress,
            Guid.NewGuid(), Guid.NewGuid(), "colm", new DateOnly(2026, 10, 29), null, Snapshot, [LineFor(ColdFlu, 2m)]);

        await using Screen screen = Open(new());
        screen.Tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
        screen.Tablet.ReadProductsByIds = (_, _, _) => { lookupCalls++; throw new InvalidOperationException("Lookup must not run."); };
        screen.Tablet.ReadPrices = (_, _) => { priceCalls++; throw new InvalidOperationException("Prices must not run."); };
        screen.Tablet.FindView = (_, id) => wrongShop && id == orderId ? new(otherShopOrder, OrderStanding.InProgress) : null;

        await screen.ShowOrder(orderId);
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Order unavailable"));

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal(0, lookupCalls);
        Assert.Equal(0, priceCalls);
    }
}

public sealed partial class TabletSessionScreenTests
{
    [Fact]
    public async Task Should_UseTargetedLookupWithoutFullCatalogScan_When_OpeningSavedCallWithStockEntries()
    {
        ProductSearchResult retired = ColdFlu with { Availability = ProductOrderability.Of(new(ProductAvailabilityState.Unavailable)) };
        ProductSearchResult tempOut = VitaminD with
        {
            Availability = ProductOrderability.Of(new(ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 11, 2)))
        };
        ProductSearchResult removed = new(Guid.NewGuid(), "REM-9", "Removed Syrup", "", "Each", null);
        TabletCall call = SavedAtMurphys(CallChannel.InPerson, null, (retired, 2m, true), (tempOut, 1m, false), (Lozenges, 5m, false), (removed, 0m, true));

        int fullIndexCalls = 0;
        List<Guid[]> lookupCalls = [];
        await using Screen screen = new(typeof(SavedCall));
        screen.Tablet.Read = (_, _) => Murphys();
        screen.Tablet.FindCallView = (_, id) => id == call.Id ? new(call, CallStanding.Unsent) : null;
        screen.Tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
        screen.Tablet.ReadProductsByIds = (_, ids, _) =>
        {
            lookupCalls.Add([.. ids]);
            Dictionary<Guid, ProductSearchResult> found = new ProductSearchResult[] { retired, tempOut, Lozenges }
                .Where(p => ids.Contains(p.Id))
                .ToDictionary(p => p.Id);
            return new("g1", found);
        };

        await screen.Open(new() { [nameof(SavedCall.Id)] = MurphysId, [nameof(SavedCall.CallId)] = call.Id });
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Murphy's Pharmacy"));

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal([retired.Id, tempOut.Id, Lozenges.Id, removed.Id], Assert.Single(lookupCalls));
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Unavailable — retired", text);
        Assert.Contains("Back in stock around 2 Nov", text);
        Assert.Contains("Removed Syrup", text);
    }

    [Fact]
    public async Task Should_SkipAllProductReads_When_OpeningSavedCallWithoutStockEntries()
    {
        TabletCall call = SavedAtMurphys(CallChannel.Phone, "Spoke with manager");
        int fullIndexCalls = 0, lookupCalls = 0;
        await using Screen screen = new(typeof(SavedCall));
        screen.Tablet.Read = (_, _) => Murphys();
        screen.Tablet.FindCallView = (_, id) => id == call.Id ? new(call, CallStanding.Unsent) : null;
        screen.Tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
        screen.Tablet.ReadProductsByIds = (_, _, _) => { lookupCalls++; throw new InvalidOperationException("Lookup must not run."); };

        await screen.Open(new() { [nameof(SavedCall.Id)] = MurphysId, [nameof(SavedCall.CallId)] = call.Id });
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Spoke with manager"));

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal(0, lookupCalls);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong-shop")]
    [InlineData("sent")]
    [InlineData("no-stock")]
    public async Task Should_SkipAllProductReads_When_EditCallNeedsNoStockLookup(string scenario)
    {
        TabletCall call = scenario switch
        {
            "wrong-shop" => SavedAtMurphys(CallChannel.InPerson, "Notes", (ColdFlu, 2m, false)) with { LocationId = Guid.NewGuid() },
            "no-stock" => SavedAtMurphys(CallChannel.Phone, "Just pitch notes"),
            _ => CountedAtMurphys
        };
        int fullIndexCalls = 0, lookupCalls = 0;
        await using Screen screen = new(typeof(RecordCall));
        screen.Tablet.Read = (_, _) => Murphys();
        screen.Tablet.FindCallView = (_, id) => scenario == "missing" ? null
            : id == call.Id ? new(call, scenario == "sent" ? CallStanding.Sent : CallStanding.Unsent) : null;
        screen.Tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
        screen.Tablet.ReadProductsByIds = (_, _, _) => { lookupCalls++; throw new InvalidOperationException("Lookup must not run."); };

        await screen.Open(new() { [nameof(RecordCall.Id)] = MurphysId, [nameof(RecordCall.CallId)] = (Guid?)call.Id });
        await screen.Until(() => !screen.Renderer.Text(screen.Id).Contains("Opening call"));

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal(0, lookupCalls);
    }

    [Fact]
    public async Task Should_UseTargetedLookupAndPreserveRemovedProductFallback_When_OpeningEditCall()
    {
        ProductSearchResult retired = ColdFlu with { Availability = ProductOrderability.Of(new(ProductAvailabilityState.Unavailable)) };
        ProductSearchResult removed = new(Guid.NewGuid(), "REM-7", "Legacy Balms", "", "Box", null);
        TabletCall call = SavedAtMurphys(CallChannel.InPerson, null, (retired, 3m, true), (removed, 1m, false));

        int fullIndexCalls = 0;
        List<Guid[]> lookupCalls = [];
        await using Screen screen = new(typeof(RecordCall));
        screen.Tablet.Read = (_, _) => Murphys();
        screen.Tablet.FindCallView = (_, id) => id == call.Id ? new(call, CallStanding.Unsent) : null;
        screen.Tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
        screen.Tablet.ReadProductsByIds = (_, ids, _) =>
        {
            lookupCalls.Add([.. ids]);
            Dictionary<Guid, ProductSearchResult> found = ids.Contains(retired.Id)
                ? new() { [retired.Id] = retired }
                : [];
            return new("g1", found);
        };

        await screen.Open(new() { [nameof(RecordCall.Id)] = MurphysId, [nameof(RecordCall.CallId)] = (Guid?)call.Id });
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Edit call"));

        Assert.Equal(0, fullIndexCalls);
        Assert.Equal([retired.Id, removed.Id], Assert.Single(lookupCalls));
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Unavailable — retired", text);
        Assert.Contains("Legacy Balms", text);
        Assert.Contains("Box", text);
    }

    [Fact]
    public async Task Should_QueryDistinctProductIdsFromCallAndResumedDraft_When_ResumingEditCall()
    {
        ProductSearchResult updatedColdFlu = ColdFlu with { Availability = ProductOrderability.Of(new(ProductAvailabilityState.Unavailable)) };
        ProductSearchResult updatedVitaminD = VitaminD with { Availability = ProductOrderability.Of(new(ProductAvailabilityState.TemporarilyUnavailable)) };
        TabletCall call = SavedAtMurphys(CallChannel.InPerson, null, (ColdFlu, 3m, true));
        CallDraft resumed = new(call.Id, CallChannel.InPerson, "", false,
            [new StockLine(ColdFlu, SuggestionSources.None, "5", true), new StockLine(VitaminD, SuggestionSources.None, "2", false)]);

        int fullIndexCalls = 0;
        List<Guid[]> lookupCalls = [];
        await using Screen screen = new(typeof(RecordCall));
        screen.Tablet.Read = (_, _) => Murphys();
        screen.Tablet.FindCallView = (_, id) => id == call.Id ? new(call, CallStanding.Unsent) : null;
        screen.Tablet.CallDrafts.KeepEdit("colm", 0, resumed);
        screen.Tablet.ReadIndex = _ => { fullIndexCalls++; throw new InvalidOperationException("Full catalog read must not run."); };
        screen.Tablet.ReadProductsByIds = (_, ids, _) =>
        {
            lookupCalls.Add([.. ids]);
            Dictionary<Guid, ProductSearchResult> found = new ProductSearchResult[] { updatedColdFlu, updatedVitaminD }
                .Where(p => ids.Contains(p.Id))
                .ToDictionary(p => p.Id);
            return new("g1", found);
        };

        await screen.Open(new() { [nameof(RecordCall.Id)] = MurphysId, [nameof(RecordCall.CallId)] = (Guid?)call.Id });
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Edit call"));

        Assert.Equal(0, fullIndexCalls);
        Guid[] queried = Assert.Single(lookupCalls);
        Assert.Equal(2, queried.Length);
        Assert.Contains(ColdFlu.Id, queried);
        Assert.Contains(VitaminD.Id, queried);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Unavailable — retired", text);
        Assert.Contains("Temporarily out of stock", text);
    }
}
