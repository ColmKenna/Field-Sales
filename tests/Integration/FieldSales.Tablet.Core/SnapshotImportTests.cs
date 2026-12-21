using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>The staged import (SnapshotStore.Apply): it reads the downloaded file once, hashing it as it decompresses, and
/// imports in batches of <see cref="SnapshotStore.BatchRows"/> rows.</summary>
[Trait("Category", "Integration")]
public sealed class SnapshotImportTests : IDisposable
{
    private readonly TestTablet tablet = new();
    public void Dispose() => tablet.Dispose();

    private SnapshotStore Store() => new(tablet.Workspace(), tablet.Clock);

    [Theory]
    [InlineData("byte-flipped")]
    [InlineData("bytes-appended")]
    public async Task Should_RefuseTheDownloadAndKeepTheOldSnapshot_When_TheFileNoLongerMatchesItsHash(string damage)
    {
        ActiveSnapshot old = await tablet.SyncAsync(Snapshots.Build("colm", locations: 2, products: 20));
        EncodedSnapshot next = EncodedSnapshot.From(Snapshots.Build("colm", locations: 3, products: 30, label: "N"));
        byte[] file = damage == "byte-flipped" ? [.. next.Gzip] : [.. next.Gzip, .. "trailing"u8.ToArray()];
        if (damage == "byte-flipped") file[file.Length / 2] ^= 0x5A;
        string gzip = Path.Combine(tablet.Root, "next.gz");
        await File.WriteAllBytesAsync(gzip, file);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => Store().ApplyAsync(gzip, next.Expected));

        Assert.Equal("The downloaded snapshot does not match its hash.", refused.Message);
        Assert.Equal(old.Generation, Store().ReadActive()!.Generation);
        Assert.DoesNotContain(Store().Generations(), row => row.State == "staged");
    }

    [Fact]
    public async Task Should_ImportEveryRow_When_TheSnapshotSpansSeveralBatches()
    {
        TabletSnapshot large = Snapshots.Build("colm", locations: 3, products: 1500);
        Assert.True(large.Products.Count + large.BasePrices.Count > 2 * SnapshotStore.BatchRows);
        EncodedSnapshot encoded = EncodedSnapshot.From(large);
        string gzip = Path.Combine(tablet.Root, "large.gz");
        Directory.CreateDirectory(tablet.Root);
        await File.WriteAllBytesAsync(gzip, encoded.Gzip);

        ActiveSnapshot active = await Store().ApplyAsync(gzip, encoded.Expected);

        Assert.Equal(large.Manifest.Counts, active.Manifest.Counts);
        Assert.Equal(large.Locations.Count + large.Categories.Count + large.Products.Count + large.BasePrices.Count,
            Store().Generations().Single(row => row.Generation == active.Generation).Rows);
    }

    [Fact]
    public async Task Should_CountRowsAcrossAllChildTables_When_QueryingGenerations()
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid locationId = baseline.Locations[0].Id;
        Guid customerId = baseline.Locations[0].CustomerId;
        Guid productId = baseline.Products[0].Id;
        Guid tierId = Guid.NewGuid();
        Guid orderId = Guid.NewGuid();
        Guid lineId = Guid.NewGuid();
        Guid removedLineId = Guid.NewGuid();

        TabletSnapshot full = baseline with
        {
            ProductAttributes = [new(productId, 0, "Pack", "Box", false)],
            LastStockCheckLines = [new(locationId, productId)],
            RecentOrderLines = [new(locationId, productId, [new(6m, "Each")])],
            LastCallLowLines = [new(locationId, Guid.NewGuid(), new DateOnly(2026, 9, 28), productId)],
            PriceTiers = [new(tierId, "Gold", SnapshotTierShapes.Percentage, 10m)],
            PriceTierTerms = [new(tierId, productId, 15m, null)],
            CustomerTiers = [new(customerId, tierId)],
            QuantityBreaks = [new(productId, 10m, 2.00m)],
            SentOrders = [new(orderId, locationId, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 30))],
            OrderDespatches = [new(orderId, lineId, new DateOnly(2026, 10, 1), 6m)],
            RemovedLines = [new(orderId, removedLineId, "Widget", "no longer available", new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero), null)],
            Manifest = baseline.Manifest with
            {
                Counts = baseline.Manifest.Counts with
                {
                    ProductAttributes = 1,
                    LastStockCheckLines = 1,
                    RecentOrderLines = 1,
                    LastCallLowLines = 1,
                    PriceTiers = 1,
                    PriceTierTerms = 1,
                    CustomerTiers = 1,
                    QuantityBreaks = 1,
                    SentOrders = 1,
                    OrderDespatches = 1,
                    RemovedLines = 1
                }
            }
        };

        ActiveSnapshot active = await tablet.SyncAsync(full);

        // 1 location + 2 categories + 1 product + 1 base price + 1 attribute + 1 stock check + 1 recent order + 1 quantity
        // + 1 last call low + 1 price tier + 1 tier term + 1 customer tier + 1 quantity break + 1 sent order + 1 despatch + 1 removed line = 17 rows
        long expectedRows = full.Locations.Count + full.Categories.Count + full.Products.Count + full.BasePrices.Count
            + full.ProductAttributes!.Count + full.LastStockCheckLines!.Count + full.RecentOrderLines!.Count
            + full.RecentOrderLines[0].Quantities!.Count + full.LastCallLowLines!.Count
            + full.PriceTiers!.Count + full.PriceTierTerms!.Count + full.CustomerTiers!.Count + full.QuantityBreaks!.Count
            + full.SentOrders!.Count + full.OrderDespatches!.Count + full.RemovedLines!.Count;

        Assert.Equal(expectedRows, Store().Generations().Single(row => row.Generation == active.Generation).Rows);

        // Two more syncs retire the full generation; purging removes all 16 child tables and the generation row.
        await tablet.SyncAsync(Snapshots.Build("colm", locations: 1, products: 1, label: "B", version: SnapshotContract.CurrentVersion));
        await tablet.SyncAsync(Snapshots.Build("colm", locations: 1, products: 1, label: "C", version: SnapshotContract.CurrentVersion));
        Assert.Contains(Store().Generations(), row => row.Generation == active.Generation && row.State == "retired" && row.Rows == expectedRows);

        await Store().PurgeRetiredAsync();
        Assert.DoesNotContain(Store().Generations(), row => row.Generation == active.Generation);
    }
}
