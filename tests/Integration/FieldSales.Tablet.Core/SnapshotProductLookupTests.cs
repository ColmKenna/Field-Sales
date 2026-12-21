using FieldSales.Catalogue.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Integration")]
public sealed class SnapshotProductLookupTests : IDisposable
{
    private readonly TestTablet tablet = new();
    public void Dispose() => tablet.Dispose();

    [Fact]
    public async Task Should_MatchFullProductIndexMetadataAndAvailability_When_ReadingTargetedProductIds()
    {
        TabletSnapshot day = Snapshots.Build("colm", locations: 1, products: 5, version: "1.8");
        DateOnly back = new(2026, 10, 25);
        SnapshotProduct activeMeasured = day.Products[0] with
        {
            Name = "Olive Oil Bulk", Unit = "Litre", QuantityStep = 0.5m, MinimumQuantity = 2.5m
        };
        SnapshotProduct retired = day.Products[1] with
        {
            Name = "Autumn Cough Syrup 100ml", AvailabilityState = ProductAvailabilityState.Unavailable
        };
        SnapshotProduct temporary = day.Products[2] with
        {
            Name = "SPF30 Sun Lotion 200ml", AvailabilityState = ProductAvailabilityState.TemporarilyUnavailable,
            ExpectedBack = back
        };
        SnapshotProduct undated = day.Products[3] with
        {
            AvailabilityState = ProductAvailabilityState.TemporarilyUnavailable
        };
        SnapshotProduct unselected = day.Products[4];
        Guid removedId = Guid.NewGuid();

        await tablet.SyncAsync(day with { Products = [activeMeasured, retired, temporary, undated, unselected] });

        SnapshotStore store = new(tablet.Workspace(), tablet.Clock);
        ProductSearchIndex full = store.ReadProductIndex(day.Manifest.BuildDate);

        // Without prices: matches all product fields and availability, excludes unselected and removed IDs.
        Guid[] requested = [activeMeasured.Id, retired.Id, temporary.Id, undated.Id, retired.Id, removedId];
        SnapshotProductLookup lookup = store.ReadProductLookup(requested);

        Assert.Equal(full.Generation, lookup.Generation);
        Assert.Equal(4, lookup.Count);
        Assert.False(lookup.Contains(unselected.Id));
        Assert.False(lookup.Contains(removedId));
        Assert.Null(lookup.Find(removedId));

        foreach (Guid id in new[] { activeMeasured.Id, retired.Id, temporary.Id, undated.Id })
        {
            ProductSearchResult expected = full.Find(id)!;
            ProductSearchResult actual = lookup.Find(id)!;
            Assert.Equal(expected.Id, actual.Id);
            Assert.Equal(expected.Code, actual.Code);
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.Unit, actual.Unit);
            Assert.Equal(expected.QuantityStep, actual.QuantityStep);
            Assert.Equal(expected.MinimumQuantity, actual.MinimumQuantity);
            Assert.Equal(expected.Availability, actual.Availability);
            Assert.Null(actual.Price);
        }

        // With priceDay: resolves the same base prices as ReadProductIndex.
        SnapshotProductLookup priced = store.ReadProductLookup(requested, day.Manifest.BuildDate);
        Assert.Equal(full.Generation, priced.Generation);
        foreach (Guid id in new[] { activeMeasured.Id, retired.Id, temporary.Id, undated.Id })
            Assert.Equal(full.Find(id)!.Price, priced.Find(id)!.Price);
    }

    [Fact]
    public async Task Should_ReturnActiveGenerationAndEmptyLookup_When_ProductIdsIsEmpty()
    {
        TabletSnapshot day = Snapshots.Build("colm", locations: 1, products: 3, version: "1.8");
        await tablet.SyncAsync(day);

        SnapshotStore store = new(tablet.Workspace(), tablet.Clock);
        ProductSearchIndex full = store.ReadProductIndex(day.Manifest.BuildDate);
        SnapshotProductLookup lookup = store.ReadProductLookup([]);

        Assert.Equal(full.Generation, lookup.Generation);
        Assert.Equal(0, lookup.Count);
    }

    [Fact]
    public void Should_ReturnNullGenerationAndEmptyLookup_When_NoSnapshotIsActive()
    {
        SnapshotStore store = new(tablet.Workspace(), tablet.Clock);
        SnapshotProductLookup lookup = store.ReadProductLookup([Guid.NewGuid()]);

        Assert.Null(lookup.Generation);
        Assert.Equal(0, lookup.Count);
    }

    [Fact]
    public async Task Should_HandleChunkedLookup_When_RequestingMoreThan500ProductIds()
    {
        TabletSnapshot day = Snapshots.Build("colm", locations: 1, products: 520, version: "1.8");
        await tablet.SyncAsync(day);

        SnapshotStore store = new(tablet.Workspace(), tablet.Clock);
        Guid[] ids = [.. day.Products.Select(p => p.Id)];
        SnapshotProductLookup lookup = store.ReadProductLookup(ids);

        Assert.Equal(520, lookup.Count);
        Assert.True(lookup.Contains(ids[0]));
        Assert.True(lookup.Contains(ids[500]));
        Assert.True(lookup.Contains(ids[519]));
    }
}
