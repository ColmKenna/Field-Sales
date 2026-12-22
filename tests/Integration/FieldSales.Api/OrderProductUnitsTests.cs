using System.Data;
using System.Text.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Catalogue")]
public sealed class OrderProductUnitsTests(SqlServerFixture sql)
{
    private const string PreviousMigration = "20261221145208_ScopeProductRetirementImpactIndexes";

    [Fact]
    public async Task Should_BackfillHistoricalOrdersWithExactParity_When_AddOrderProductUnitsMigrationIsApplied()
    {
        string connectionString = sql.CreateConnectionString("OrderProductUnitsBackfill");
        var options = new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(connectionString).Options;

        await using var db = new OrderingDbContext(options);
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);

        try
        {
            Guid productA = Guid.NewGuid();
            Guid productB = Guid.NewGuid();
            Guid productZero = Guid.NewGuid();

            // Seed historical orders across every lifecycle status (Pending, Accepted, Held, Rejected),
            // including repeated (ProductId, Unit) lines on one order and multiple units on one order.
            DateTimeOffset received = new(2026, 9, 15, 10, 0, 0, TimeSpan.Zero);
            await SeedHistoricalOrderAsync(db, received, OrderLifecycleStatus.Pending, (productA, "Each"));
            await SeedHistoricalOrderAsync(db, received.AddMinutes(1), OrderLifecycleStatus.Accepted, (productA, "Each"), (productA, "Each"));
            await SeedHistoricalOrderAsync(db, received.AddMinutes(2), OrderLifecycleStatus.Held, (productA, "Each"), (productA, "kg"));
            await SeedHistoricalOrderAsync(db, received.AddMinutes(3), OrderLifecycleStatus.Rejected, (productA, "litre"), (productB, "kg"));
            await SeedHistoricalOrderAsync(db, received.AddMinutes(4), OrderLifecycleStatus.Accepted, (productB, "Each"), (productB, "kg"));

            ProductOrderUnit[] legacyA = await LegacyOpenJsonCountAsync(db, productA);
            ProductOrderUnit[] legacyB = await LegacyOpenJsonCountAsync(db, productB);
            ProductOrderUnit[] legacyZero = await LegacyOpenJsonCountAsync(db, productZero);

            // Apply the AddOrderProductUnits migration and verify exact parity with the legacy OPENJSON query.
            await migrator.MigrateAsync();

            ProductOrderUnit[] indexedA = await ProductOrderUnits.CountAsync(db, productA, CancellationToken.None);
            ProductOrderUnit[] indexedB = await ProductOrderUnits.CountAsync(db, productB, CancellationToken.None);
            ProductOrderUnit[] indexedZero = await ProductOrderUnits.CountAsync(db, productZero, CancellationToken.None);

            Assert.Equal([new("Each", 3), new("kg", 1), new("litre", 1)], legacyA);
            Assert.Equal(legacyA, indexedA);
            Assert.Equal([new("kg", 2), new("Each", 1)], legacyB);
            Assert.Equal(legacyB, indexedB);
            Assert.Empty(legacyZero);
            Assert.Empty(indexedZero);

            Assert.Equal(8, await db.OrderProductUnits.CountAsync());

            // Roll back the migration and confirm OrderProductUnits is dropped, then re-apply and confirm parity again.
            await migrator.MigrateAsync(PreviousMigration);
            int tableExistsAfterDown = await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] = 'OrderProductUnits'").SingleAsync();
            Assert.Equal(0, tableExistsAfterDown);

            await migrator.MigrateAsync();
            Assert.Equal(legacyA, await ProductOrderUnits.CountAsync(db, productA, CancellationToken.None));
            Assert.Equal(legacyB, await ProductOrderUnits.CountAsync(db, productB, CancellationToken.None));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Should_PopulateOrderProductUnitsAtomicallyAndSeekCoveringIndex_When_OrdersAreReceivedAndResent()
    {
        string connectionString = sql.CreateConnectionString("OrderProductUnitsLive");
        var options = new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(connectionString).Options;

        await using var db = new OrderingDbContext(options);
        await db.Database.MigrateAsync();

        try
        {
            Guid productA = Guid.NewGuid();
            Guid productB = Guid.NewGuid();
            Guid orderId = Guid.NewGuid();

            TabletOrder order = BuildOrder(orderId,
                (productA, "Each"),
                (productA, "Each"), // Repeated (ProductId, Unit) on the same order -> 1 row.
                (productA, "kg"),
                (productB, "litre"));

            ReceiveResult first = await OrderingTestSupport.ReceiveAsync(db, orderId, order: order);
            Assert.Equal(ReceiveOutcome.Received, first.Outcome);

            // Duplicate resend (identical body) and modified resend must insert no extra rows.
            ReceiveResult identicalResend = await OrderingTestSupport.ReceiveAsync(db, orderId, order: order);
            Assert.Equal(ReceiveOutcome.AlreadyReceived, identicalResend.Outcome);

            TabletOrder modified = BuildOrder(orderId, (productA, "metre"));
            ReceiveResult modifiedResend = await OrderingTestSupport.ReceiveAsync(db, orderId, order: modified);
            Assert.Equal(ReceiveOutcome.AlreadyReceived, modifiedResend.Outcome);

            OrderProductUnit[] rows = await db.OrderProductUnits.AsNoTracking()
                .Where(row => row.OrderId == orderId)
                .OrderBy(row => row.ProductId)
                .ThenBy(row => row.Unit)
                .ToArrayAsync();

            Assert.Equal(3, rows.Length);
            Assert.Equal([new("Each", 1), new("kg", 1)], await ProductOrderUnits.CountAsync(db, productA, CancellationToken.None));
            Assert.Equal([new("litre", 1)], await ProductOrderUnits.CountAsync(db, productB, CancellationToken.None));

            // Confirm CountAsync executes a covering index seek on IX_OrderProductUnits_ProductId_Unit without touching ReceivedWork.
            string querySql = db.OrderProductUnits
                .AsNoTracking()
                .Where(item => item.ProductId == productA)
                .GroupBy(item => item.Unit)
                .Select(group => new { Unit = group.Key, Orders = group.Count() })
                .ToQueryString();

            string planXml = await ShowPlanXmlAsync(connectionString, querySql);
            Assert.Contains("IX_OrderProductUnits_ProductId_Unit", planXml);
            Assert.Contains("PhysicalOp=\"Index Seek\"", planXml);
            Assert.DoesNotContain("ReceivedWork", planXml);
            Assert.DoesNotContain("OPENJSON", planXml, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task SeedHistoricalOrderAsync(OrderingDbContext db, DateTimeOffset receivedUtc,
        OrderLifecycleStatus status, params (Guid ProductId, string Unit)[] lines)
    {
        Guid orderId = Guid.NewGuid();
        TabletOrder order = BuildOrder(orderId, lines);
        string body = JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder);

        ReceivedOrder row = ReceivedOrder.Pending(order, receivedUtc, receivedUtc.AddHours(1));
        switch (status)
        {
            case OrderLifecycleStatus.Accepted:
                row.Accept(receivedUtc.AddHours(2));
                break;
            case OrderLifecycleStatus.Held:
                row.Hold("Price check", "orla", receivedUtc.AddMinutes(10));
                break;
            case OrderLifecycleStatus.Rejected:
                row.Reject("Duplicate", "orla", receivedUtc.AddMinutes(10));
                break;
        }

        db.ReceivedWork.Add(ReceivedWork.Create(orderId, ReceivedWorkKind.Order, "colm", receivedUtc,
            new string('a', 64), body));
        db.Orders.Add(row);
        await db.SaveChangesAsync();
    }

    private static TabletOrder BuildOrder(Guid id, params (Guid ProductId, string Unit)[] lines)
    {
        Guid location = Guid.NewGuid();
        return new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, location, location, "colm",
            new DateOnly(2026, 9, 15), null, OrderingTestSupport.Morning,
            [.. lines.Select((line, index) => new OrderLine(Guid.NewGuid(), line.ProductId,
                $"P-{index + 1}", $"Product {index + 1}", 2m, line.Unit,
                new OrderLinePrice(4.50m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                    [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 4.50m, true)]),
                OrderingTestSupport.Morning))]);
    }

    private static async Task<ProductOrderUnit[]> LegacyOpenJsonCountAsync(OrderingDbContext ordering, Guid productId)
    {
        LegacyUnitCount[] counts = await ordering.Database.SqlQuery<LegacyUnitCount>($"""
            SELECT [line].[Unit], COUNT(DISTINCT [o].[Id]) AS [Orders]
            FROM [Orders] AS [o]
            INNER JOIN [ReceivedWork] AS [w] ON [w].[Id] = [o].[Id]
            CROSS APPLY OPENJSON([w].[Body], '$.lines')
                WITH ([ProductId] uniqueidentifier '$.productId', [Unit] nvarchar(20) '$.unit') AS [line]
            WHERE [line].[ProductId] = {productId} AND [line].[Unit] IS NOT NULL
            GROUP BY [line].[Unit]
            """).ToArrayAsync();
        return [.. counts.OrderByDescending(count => count.Orders).ThenBy(count => count.Unit, StringComparer.Ordinal)
            .Select(count => new ProductOrderUnit(count.Unit, count.Orders))];
    }

    private static async Task<string> ShowPlanXmlAsync(string connectionString, string querySql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var on = connection.CreateCommand())
        {
            on.CommandText = "SET SHOWPLAN_XML ON;";
            await on.ExecuteNonQueryAsync();
        }
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = querySql;
            object? result = await cmd.ExecuteScalarAsync();
            return result?.ToString() ?? "";
        }
        finally
        {
            await using var off = connection.CreateCommand();
            off.CommandText = "SET SHOWPLAN_XML OFF;";
            await off.ExecuteNonQueryAsync();
        }
    }

    private sealed class LegacyUnitCount
    {
        public string Unit { get; init; } = "";
        public int Orders { get; init; }
    }
}
