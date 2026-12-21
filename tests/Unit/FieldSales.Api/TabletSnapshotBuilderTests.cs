using System.Text.Json;
using FieldSales.Api.Coverage;
using FieldSales.Api.TabletSync;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class TabletSnapshotBuilderTests
{
    private static readonly DateTimeOffset FixedUtc = new(2026, 7, 14, 23, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" colm")]
    [InlineData("colm ")]
    [InlineData("colm\t1")]
    public async Task Should_RejectInvalidRepSubjectWithoutCallingReaders_When_BuildingSnapshot(string invalidSubject)
    {
        var directory = new Mock<IDirectorySnapshotReader>(MockBehavior.Strict);
        var catalogue = new Mock<ICatalogueSnapshotReader>(MockBehavior.Strict);
        var ordering = new Mock<IOrderingSnapshotReader>(MockBehavior.Strict);
        var builder = new TabletSnapshotBuilder(directory.Object, catalogue.Object, ordering.Object, new FakeTimeProvider(FixedUtc));

        CoverageValidationException ex = await Assert.ThrowsAsync<CoverageValidationException>(
            () => builder.BuildAsync(invalidSubject, CancellationToken.None));

        Assert.Equal("RepSubject", ex.Field);
        directory.VerifyNoOtherCalls();
        catalogue.VerifyNoOtherCalls();
        ordering.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_HandleEmptyLocationsAndProductsWithZeroManifestCounts_When_ReadersReturnEmpty()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 20, 8, 15, 0, TimeSpan.Zero));
        var directory = new Mock<IDirectorySnapshotReader>();
        var catalogue = new Mock<ICatalogueSnapshotReader>();
        var ordering = new Mock<IOrderingSnapshotReader>();

        directory.Setup(r => r.ReadLocationsAsync("colm", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        catalogue.Setup(r => r.ReadCatalogueAsync("colm", new DateOnly(2026, 11, 20), It.IsAny<CancellationToken>()))
            .ReturnsAsync(([], [], [], []));
        catalogue.Setup(r => r.ReadPricingAsync(
                It.Is<Guid[]>(ids => ids.Length == 0),
                It.Is<HashSet<Guid>>(set => set.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(([], [], [], []));
        ordering.Setup(r => r.ReadLastStockChecksAsync(
                It.Is<HashSet<Guid>>(shops => shops.Count == 0),
                It.Is<HashSet<Guid>>(included => included.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        ordering.Setup(r => r.ReadRecentOrdersAsync(
                It.Is<HashSet<Guid>>(shops => shops.Count == 0),
                It.Is<HashSet<Guid>>(included => included.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        ordering.Setup(r => r.ReadLastCallLowLinesAsync(
                It.Is<HashSet<Guid>>(shops => shops.Count == 0),
                It.Is<HashSet<Guid>>(included => included.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        ordering.Setup(r => r.ReadSentOrdersAsync(
                "colm",
                It.Is<HashSet<Guid>>(shops => shops.Count == 0),
                clock.GetUtcNow(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(([], [], []));

        var builder = new TabletSnapshotBuilder(directory.Object, catalogue.Object, ordering.Object, clock);

        TabletSnapshot snapshot = await builder.BuildAsync("colm", CancellationToken.None);

        Assert.Equal(SnapshotContract.Schema, snapshot.Manifest.Schema);
        Assert.Equal(SnapshotContract.CurrentVersion, snapshot.Manifest.Version);
        Assert.Equal("colm", snapshot.Manifest.RepSubject);
        Assert.Equal(clock.GetUtcNow(), snapshot.Manifest.BuiltUtc);
        Assert.Equal(new DateOnly(2026, 11, 20), snapshot.Manifest.BuildDate);
        Assert.Equal(new SnapshotCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), snapshot.Manifest.Counts);
        Assert.Empty(snapshot.Locations);
        Assert.Empty(snapshot.Products);
        Assert.Empty(snapshot.SentOrders!);
        directory.VerifyAll();
        catalogue.VerifyAll();
        ordering.VerifyAll();
    }

    [Fact]
    public async Task Should_OrchestrateReadersUseDublinBuildDateAndAssembleManifestCounts_When_BuildingSnapshot()
    {
        // 2026-07-14T23:30:00Z is 2026-07-15 00:30 in Europe/Dublin (IST, UTC+1).
        var clock = new FakeTimeProvider(FixedUtc);
        var expectedBuildDate = new DateOnly(2026, 7, 15);
        Guid sharedCustomerId = Guid.NewGuid();
        Guid secondCustomerId = Guid.NewGuid();
        Guid shop1Id = Guid.NewGuid();
        Guid shop2Id = Guid.NewGuid();
        Guid shop3Id = Guid.NewGuid();
        Guid townId = Guid.NewGuid();
        Guid categoryId = Guid.NewGuid();
        Guid product1Id = Guid.NewGuid();
        Guid product2Id = Guid.NewGuid();
        Guid tierId = Guid.NewGuid();
        Guid callId = Guid.NewGuid();
        Guid orderId = Guid.NewGuid();
        Guid lineId = Guid.NewGuid();

        var town = new SnapshotTown(townId, "Arklow", "Wicklow");
        SnapshotLocation[] locations =
        [
            new(shop1Id, "Shop A", sharedCustomerId, "Customer One", town, "Y14 A111", null),
            new(shop2Id, "Shop B", sharedCustomerId, "Customer One", town, null, null),
            new(shop3Id, "Shop C", secondCustomerId, "Customer Two", town, null, null)
        ];
        SnapshotCategory[] categories = [new(categoryId, null, "Health")];
        SnapshotProduct[] products =
        [
            new(product1Id, "P-01", "Product One", categoryId, "Each", null, null, null),
            new(product2Id, "P-02", "Product Two", categoryId, "kg", 0.5m, 1m, null)
        ];
        SnapshotBasePrice[] basePrices =
        [
            new(product1Id, expectedBuildDate, 10.00m),
            new(product2Id, expectedBuildDate, 5.50m)
        ];
        SnapshotProductAttribute[] attributes =
        [
            new(product1Id, 0, "Weight", "200 g", false)
        ];
        SnapshotStockCheckLine[] stockChecks = [new(shop1Id, product1Id)];
        SnapshotRecentOrderLine[] recentOrders = [new(shop1Id, product1Id, [new(6m, "Each")])];
        SnapshotLastCallLowLine[] lastCallGaps = [new(shop2Id, callId, new DateOnly(2026, 7, 10), product2Id)];
        SnapshotPriceTier[] tiers = [new(tierId, "Gold", SnapshotTierShapes.Percentage, 10m)];
        SnapshotPriceTierTerm[] terms = [new(tierId, product1Id, 12m, null)];
        SnapshotCustomerTier[] held = [new(sharedCustomerId, tierId)];
        SnapshotQuantityBreak[] breaks = [new(product1Id, 10m, 8.50m)];
        SnapshotSentOrder[] sentOrders = [new(orderId, shop1Id, SnapshotOrderStatuses.Accepted, null, new DateOnly(2026, 7, 14))];
        SnapshotOrderDespatch[] despatches = [new(orderId, lineId, new DateOnly(2026, 7, 14), 6m)];
        SnapshotRemovedLine[] removedLines = [new(orderId, lineId, "Product One", "no longer available", FixedUtc, null)];

        Guid[]? capturedCustomerIds = null;
        HashSet<Guid>? capturedShops = null;
        HashSet<Guid>? capturedProducts = null;

        var directory = new Mock<IDirectorySnapshotReader>();
        var catalogue = new Mock<ICatalogueSnapshotReader>();
        var ordering = new Mock<IOrderingSnapshotReader>();

        directory.Setup(r => r.ReadLocationsAsync("colm", It.IsAny<CancellationToken>()))
            .ReturnsAsync(locations);
        catalogue.Setup(r => r.ReadCatalogueAsync("colm", expectedBuildDate, It.IsAny<CancellationToken>()))
            .ReturnsAsync((categories, products, basePrices, attributes));
        ordering.Setup(r => r.ReadLastStockChecksAsync(It.IsAny<HashSet<Guid>>(), It.IsAny<HashSet<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<HashSet<Guid>, HashSet<Guid>, CancellationToken>((shops, included, _) =>
            {
                capturedShops = [.. shops];
                capturedProducts = [.. included];
            })
            .ReturnsAsync(stockChecks);
        ordering.Setup(r => r.ReadRecentOrdersAsync(It.IsAny<HashSet<Guid>>(), It.IsAny<HashSet<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(recentOrders);
        ordering.Setup(r => r.ReadLastCallLowLinesAsync(It.IsAny<HashSet<Guid>>(), It.IsAny<HashSet<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(lastCallGaps);
        catalogue.Setup(r => r.ReadPricingAsync(It.IsAny<Guid[]>(), It.IsAny<HashSet<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<Guid[], HashSet<Guid>, CancellationToken>((customerIds, _, _) => capturedCustomerIds = customerIds)
            .ReturnsAsync((tiers, terms, held, breaks));
        ordering.Setup(r => r.ReadSentOrdersAsync("colm", It.IsAny<HashSet<Guid>>(), FixedUtc, It.IsAny<CancellationToken>()))
            .ReturnsAsync((sentOrders, despatches, removedLines));

        var builder = new TabletSnapshotBuilder(directory.Object, catalogue.Object, ordering.Object, clock);

        TabletSnapshot snapshot = await builder.BuildAsync("colm", CancellationToken.None);

        Assert.Equal(expectedBuildDate, snapshot.Manifest.BuildDate);
        Assert.Equal(FixedUtc, snapshot.Manifest.BuiltUtc);
        Assert.Equal(new SnapshotCounts(3, 1, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1), snapshot.Manifest.Counts);
        Assert.Equal(locations, snapshot.Locations);
        Assert.Equal(categories, snapshot.Categories);
        Assert.Equal(products, snapshot.Products);
        Assert.Equal(basePrices, snapshot.BasePrices);
        Assert.Equal(attributes, snapshot.ProductAttributes);
        Assert.Equal(stockChecks, snapshot.LastStockCheckLines);
        Assert.Equal(recentOrders, snapshot.RecentOrderLines);
        Assert.Equal(lastCallGaps, snapshot.LastCallLowLines);
        Assert.Equal(tiers, snapshot.PriceTiers);
        Assert.Equal(terms, snapshot.PriceTierTerms);
        Assert.Equal(held, snapshot.CustomerTiers);
        Assert.Equal(breaks, snapshot.QuantityBreaks);
        Assert.Equal(sentOrders, snapshot.SentOrders);
        Assert.Equal(despatches, snapshot.OrderDespatches);
        Assert.Equal(removedLines, snapshot.RemovedLines);

        Assert.NotNull(capturedCustomerIds);
        Assert.Equal(2, capturedCustomerIds.Length);
        Assert.Equal(new HashSet<Guid> { sharedCustomerId, secondCustomerId }, [.. capturedCustomerIds]);
        Assert.Equal(new HashSet<Guid> { shop1Id, shop2Id, shop3Id }, capturedShops);
        Assert.Equal(new HashSet<Guid> { product1Id, product2Id }, capturedProducts);
    }

    [Fact]
    public void Should_DeserializeReceivedOrderBodyIntact_When_CallingOrderingSnapshotReaderHelper()
    {
        string body = """
            {"schema":"field-sales-order","version":1,"id":"7a1f2b30-0000-0000-0000-000000000001","state":"ReadyToSend",
            "locationId":"55000000-0000-0000-0000-000000000001","orderedById":"55000000-0000-0000-0000-000000000001",
            "capturingRep":"colm","takenOn":"2026-10-29","callId":null,"snapshot":{"version":"1.9","builtUtc":"2026-10-29T06:30:00+00:00"},
            "lines":[{"id":"8b2e3c40-0000-0000-0000-000000000001","productId":"66000000-0000-0000-0000-000000000001",
            "productCode":"VITD-1000-90","productName":"Vitamin D 1000IU 90s","quantity":12,"unit":"Each",
            "price":{"amount":12.50,"kind":"Base","label":"Base price","candidates":[{"kind":"Base","label":"Base price","amount":12.50,"isWinner":true}]},
            "snapshot":{"version":"1.9","builtUtc":"2026-10-29T06:30:00+00:00"}}]}
            """.ReplaceLineEndings("");

        TabletOrder order = OrderingSnapshotReader.DeserializeOrder(body);

        Assert.Equal(Guid.Parse("7a1f2b30-0000-0000-0000-000000000001"), order.Id);
        Assert.Equal(Guid.Parse("55000000-0000-0000-0000-000000000001"), order.LocationId);
        Assert.Equal("colm", order.CapturingRep);
        OrderLine line = Assert.Single(order.Lines);
        Assert.Equal(Guid.Parse("8b2e3c40-0000-0000-0000-000000000001"), line.Id);
        Assert.Equal(Guid.Parse("66000000-0000-0000-0000-000000000001"), line.ProductId);
        Assert.Equal("Vitamin D 1000IU 90s", line.ProductName);
        Assert.Equal(12m, line.Quantity);
        Assert.Equal("Each", line.Unit);
    }

    [Fact]
    public void Should_ThrowJsonException_When_ReceivedOrderBodyIsMalformed()
    {
        Assert.Throws<JsonException>(() => OrderingSnapshotReader.DeserializeOrder("{not-valid-json"));
    }
}
