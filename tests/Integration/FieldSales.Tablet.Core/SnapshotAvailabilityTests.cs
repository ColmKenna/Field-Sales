using FieldSales.Catalogue.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Integration")]
public sealed class SnapshotAvailabilityTests : IDisposable
{
    private readonly TestTablet tablet = new();
    public void Dispose() => tablet.Dispose();

    [Fact]
    public async Task Should_KeepProductsFindableAndCountable_When_TheSnapshotMarksThemUnavailable()
    {
        TabletSnapshot day = Snapshots.Build("colm", locations: 1, products: 3, version: "1.8");
        DateOnly back = new(2026, 10, 25);
        SnapshotProduct retired = day.Products[0] with
        {
            Name = "Autumn Cough Syrup 100ml", AvailabilityState = ProductAvailabilityState.Unavailable
        };
        SnapshotProduct temporary = day.Products[1] with
        {
            Name = "SPF30 Sun Lotion 200ml", AvailabilityState = ProductAvailabilityState.TemporarilyUnavailable,
            ExpectedBack = back
        };
        SnapshotProduct undated = day.Products[2] with { AvailabilityState = ProductAvailabilityState.TemporarilyUnavailable };
        await tablet.SyncAsync(day with { Products = [retired, temporary, undated] });

        var store = new SnapshotStore(tablet.Workspace(), tablet.Clock);
        ProductSearchIndex index = store.ReadProductIndex(day.Manifest.BuildDate);
        Assert.Equal(3, index.Count);
        Assert.Equal(NotOrderableReason.Retired, Assert.Single(index.Search("Autumn Cough").Results).Availability.Reason);
        Assert.Equal(back, Assert.Single(index.Search("SPF30").Results).Availability.ExpectedBack);
        Assert.Null(index.Find(undated.Id)!.Availability.ExpectedBack);
        var pad = Assert.Single(Assert.Single(index.Pad.Categories).Subcategories).Products;
        Assert.Equal(3, pad.Count);
        var page = store.ReadProducts(0);
        Assert.Equal(3, page.Products.Count);
        foreach (SnapshotProduct product in new[] { retired, temporary, undated })
        {
            Orderability expected = ProductOrderability.Of(new(product.AvailabilityState, product.ExpectedBack));
            Assert.False(expected.IsOrderable);
            Assert.Equal(expected, index.Find(product.Id)!.Availability);
            Assert.Equal(expected, pad.Single(p => p.Id == product.Id).Availability);
            Assert.Equal(expected, page.Products.Single(p => p.Id == product.Id).Availability);
            Assert.Equal(product, store.ReadProduct(product.Id)!.Product);
            Assert.Equal(product, store.ReadOrderableProduct(product.Id, day.Manifest.BuildDate)!.Product);
        }

        var calls = new CallStore(tablet.Workspace(), tablet.Clock);
        var saved = calls.Save(Guid.NewGuid(), day.Locations[0].Id, new(FieldSales.Calls.Contracts.CallChannel.InPerson, null,
            [.. page.Products.Select(p => new FieldSales.Calls.Contracts.CallStockEntry(p.Id, p.Code, p.Name, "Each", 4m))]));
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal(3, saved.Call!.StockEntries!.Count);

        tablet.Clock.Advance(TimeSpan.FromDays(1));
        await tablet.SyncAsync(day);
        Assert.True(store.ReadProductIndex(day.Manifest.BuildDate).Find(retired.Id)!.Availability.IsOrderable);
    }

    [Fact]
    public async Task Should_TreatProductsAsActive_When_A17SnapshotHasNoAvailabilityFields()
    {
        TabletSnapshot day = Snapshots.Build("colm", locations: 1, products: 1, version: "1.7");
        await tablet.SyncAsync(day);
        var store = new SnapshotStore(tablet.Workspace(), tablet.Clock);
        Guid id = day.Products[0].Id;
        Assert.Equal(ProductAvailabilityState.Active, store.ReadProduct(id)!.Product.AvailabilityState);
        Assert.True(store.ReadProductIndex(day.Manifest.BuildDate).Find(id)!.Availability.IsOrderable);
    }
}
