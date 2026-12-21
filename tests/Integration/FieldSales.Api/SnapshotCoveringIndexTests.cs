using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Api.TabletSync;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "TabletSync")]
public sealed class SnapshotCoveringIndexTests(SqlServerFixture sql)
{
    private const string PreviousMigration = "20261220181239_AddOrderReceiveChecked";

    [Fact]
    public async Task Should_CreateAndDropSnapshotCoveringIndexesAndPreserveSnapshotResults_When_MigrationIsAppliedAndRolledBack()
    {
        string connectionString = sql.CreateConnectionString("SnapshotIndexes");
        var options = new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(connectionString).Options;

        await using var db = new OrderingDbContext(options);
        await db.Database.MigrateAsync();

        try
        {
            string[] expectedIndexes =
            [
                "IX_ReceivedCalls_FollowUpOf",
                "IX_Orders_CapturingRep_ReceivedUtc",
                "IX_Orders_LocationId_TakenOn",
                "IX_Orders_LocationId_Status_TakenOn_ReceivedUtc"
            ];

            string[] existingAfterUp = await ExistingIndexNamesAsync(db);
            Assert.Equal(expectedIndexes.OrderBy(name => name), existingAfterUp.OrderBy(name => name));

            string? followUpFilter = await db.Database.SqlQuery<string?>($"""
                SELECT [filter_definition] AS [Value]
                FROM sys.indexes
                WHERE [name] = 'IX_ReceivedCalls_FollowUpOf'
                """).SingleAsync();
            Assert.Equal("([FollowUpOf] IS NOT NULL)", followUpFilter);

            (Guid locationId, Guid productA, Guid productB, DateTimeOffset builtUtc) = await SeedScenarioAsync(db);
            HashSet<Guid> shops = [locationId];
            HashSet<Guid> products = [productA, productB];

            var reader = new OrderingSnapshotReader(db, Options.Create(new TabletSnapshotOptions()));
            var stockChecksWithIndexes = await reader.ReadLastStockChecksAsync(shops, products, CancellationToken.None);
            var lastCallGapsWithIndexes = await reader.ReadLastCallLowLinesAsync(shops, products, CancellationToken.None);
            var sentOrdersWithIndexes = await reader.ReadSentOrdersAsync("colm", shops, builtUtc, CancellationToken.None);

            Assert.Equal(new[] { productA, productB }.OrderBy(id => id), stockChecksWithIndexes.Select(line => line.ProductId).OrderBy(id => id));
            Assert.Equal([productB], lastCallGapsWithIndexes.Select(line => line.ProductId));
            Assert.Single(sentOrdersWithIndexes.Sent);

            // Roll back the migration and verify the three new indexes are dropped while the existing recent-orders index stays.
            IMigrator migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousMigration);

            string[] existingAfterDown = await ExistingIndexNamesAsync(db);
            Assert.Equal(["IX_Orders_LocationId_Status_TakenOn_ReceivedUtc"], existingAfterDown);

            var stockChecksWithoutIndexes = await reader.ReadLastStockChecksAsync(shops, products, CancellationToken.None);
            var lastCallGapsWithoutIndexes = await reader.ReadLastCallLowLinesAsync(shops, products, CancellationToken.None);
            var sentOrdersWithoutIndexes = await reader.ReadSentOrdersAsync("colm", shops, builtUtc, CancellationToken.None);

            Assert.Equal(stockChecksWithoutIndexes, stockChecksWithIndexes);
            Assert.Equal(lastCallGapsWithoutIndexes, lastCallGapsWithIndexes);
            Assert.Equal(sentOrdersWithoutIndexes.Sent, sentOrdersWithIndexes.Sent);
            Assert.Equal(sentOrdersWithoutIndexes.Despatches, sentOrdersWithIndexes.Despatches);
            Assert.Equal(sentOrdersWithoutIndexes.Removed, sentOrdersWithIndexes.Removed);

            // Re-apply to verify clean idempotent upgrade.
            await migrator.MigrateAsync();
            string[] existingAfterReapply = await ExistingIndexNamesAsync(db);
            Assert.Equal(expectedIndexes.OrderBy(name => name), existingAfterReapply.OrderBy(name => name));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task<string[]> ExistingIndexNamesAsync(OrderingDbContext db)
    {
        return await db.Database.SqlQuery<string>($"""
            SELECT [name] AS [Value]
            FROM sys.indexes
            WHERE [name] IN ('IX_ReceivedCalls_FollowUpOf', 'IX_Orders_CapturingRep_ReceivedUtc', 'IX_Orders_LocationId_TakenOn', 'IX_Orders_LocationId_Status_TakenOn_ReceivedUtc')
            """).ToArrayAsync();
    }

    private static async Task<(Guid LocationId, Guid ProductA, Guid ProductB, DateTimeOffset BuiltUtc)> SeedScenarioAsync(OrderingDbContext db)
    {
        Guid locationId = Guid.NewGuid();
        Guid productA = Guid.NewGuid();
        Guid productB = Guid.NewGuid();
        DateTimeOffset builtUtc = new(2026, 9, 30, 8, 0, 0, TimeSpan.Zero);
        DateOnly callDate = new(2026, 9, 25);

        Guid rootCallId = Guid.NewGuid();
        Guid followUpCallId = Guid.NewGuid();
        Guid orderId = Guid.NewGuid();

        var callSnapshotRef = new CallSnapshotRef("1.9", builtUtc.AddDays(-5));
        var rootTabletCall = new TabletCall(CallContract.Schema, CallContract.CurrentVersion, rootCallId, locationId, "colm",
            callDate, builtUtc.AddDays(-5), CallChannel.InPerson, callSnapshotRef,
            StockEntries: [new(productA, "SKU-A", "Product A", "Each", 2m, Low: true)]);
        var followUpTabletCall = new TabletCall(CallContract.Schema, CallContract.CurrentVersion, followUpCallId, locationId, "colm",
            callDate.AddDays(1), builtUtc.AddDays(-4), CallChannel.Phone, callSnapshotRef,
            StockEntries: [new(productB, "SKU-B", "Product B", "Each", 1m, Low: true)],
            FollowUpOf: rootCallId);

        db.ReceivedWork.AddRange(
            ReceivedWork.Create(rootCallId, ReceivedWorkKind.Call, "colm", builtUtc.AddDays(-5), new string('a', 64), "{}"),
            ReceivedWork.Create(followUpCallId, ReceivedWorkKind.Call, "colm", builtUtc.AddDays(-4), new string('b', 64), "{}"));
        db.Calls.AddRange(
            ReceivedCall.From(rootTabletCall, builtUtc.AddDays(-5)),
            ReceivedCall.From(followUpTabletCall, builtUtc.AddDays(-4)));

        var orderSnapshotRef = new OrderSnapshotRef("1.9", builtUtc.AddDays(-3));
        var orderLine = new OrderLine(Guid.NewGuid(), productA, "SKU-A", "Product A", 6m, "Each",
            new OrderLinePrice(2.50m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 2.50m, true)]),
            orderSnapshotRef);
        var tabletOrder = new TabletOrder(OrderContract.Schema, OrderContract.CurrentVersion, orderId, OrderState.ReadyToSend,
            locationId, locationId, "colm", callDate.AddDays(2), null, orderSnapshotRef, [orderLine]);
        string orderJson = JsonSerializer.Serialize(tabletOrder, OrderJsonContext.Default.TabletOrder);
        db.ReceivedWork.Add(ReceivedWork.Create(orderId, ReceivedWorkKind.Order, "colm", builtUtc.AddDays(-2), new string('c', 64), orderJson));
        db.Orders.Add(ReceivedOrder.Pending(tabletOrder, builtUtc.AddDays(-2), dueUtc: null));

        await db.SaveChangesAsync();
        return (locationId, productA, productB, builtUtc);
    }
}
