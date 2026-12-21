using System.Data.Common;
using System.Text.Json;
using System.Xml.Linq;
using FieldSales.Api.Ordering;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class ProductRetirementImpactTests(SqlServerFixture sql)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private readonly Guid _product = Guid.NewGuid();

    [Fact]
    public async Task Should_CountEachLocationAndOrderOnce_When_PreviewingRetirement()
    {
        await using var db = await OrderingTestSupport.MigratedAsync(sql, nameof(ProductRetirementImpactTests));
        for (int i = 0; i < 87; i++)
            Check(db, Guid.NewGuid(), Now, 1);
        for (int i = 1; i <= 13; i++)
            Order(db, _product).Accept(Now.AddDays(-i));
        Order(db, _product).Accept(Now.AddDays(-30));
        Order(db, _product).Accept(Now.AddDays(-30).AddSeconds(-1));
        Order(db, _product);
        Order(db, _product).Hold("Review", "office", Now);
        Order(db, _product).Reject("Duplicate", "office", Now);
        Order(db, Guid.NewGuid());
        Order(db, Guid.NewGuid()).Accept(Now);
        await db.SaveChangesAsync();

        Assert.Equal(new ProductRetirementImpact(87, 14, 2, 30),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None));
        Assert.Equal(new ProductRetirementImpact(87, 7, 2, 7),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 7, CancellationToken.None));
    }

    [Fact]
    public async Task Should_CountOnlyPositiveReadingsInTheLatestCheck_When_StockChanges()
    {
        await using var db = await OrderingTestSupport.MigratedAsync(sql, nameof(ProductRetirementImpactTests));
        Guid soldOut = Guid.NewGuid(), uncheckedShop = Guid.NewGuid(), corrected = Guid.NewGuid();
        Check(db, soldOut, Now.AddDays(-1), 5);
        Check(db, soldOut, Now, 0);
        Check(db, uncheckedShop, Now.AddDays(-1), 2);
        Check(db, uncheckedShop, Now, null);
        Guid original = Check(db, corrected, Now.AddHours(-2), 3);
        Guid followUp = Check(db, corrected, Now.AddHours(-1), 0, original);
        await db.SaveChangesAsync();

        Assert.Equal(new ProductRetirementImpact(0, 0, 0, 30),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None));

        Check(db, corrected, Now, 1, followUp);
        await db.SaveChangesAsync();
        Assert.Equal(new ProductRetirementImpact(1, 0, 0, 30),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None));
    }

    [Fact]
    public async Task Should_IgnoreHistoricalOrdersOutsideWindowAndUnrelatedLocations_When_ReadingImpact()
    {
        await using var db = await OrderingTestSupport.MigratedAsync(sql, nameof(ProductRetirementImpactTests));
        Guid otherProduct = Guid.NewGuid();
        Guid neverStockedProduct = Guid.NewGuid();

        // Historical orders outside WindowDays and rejected orders should not be counted.
        for (int i = 31; i <= 60; i++)
        {
            Order(db, _product, Now.AddDays(-i - 2), Now.AddDays(-i - 1)).Accept(Now.AddDays(-i));
            Order(db, otherProduct, Now.AddDays(-i - 2), Now.AddDays(-i - 1)).Accept(Now.AddDays(-i));
        }
        Order(db, _product).Reject("Cancelled", "office", Now);

        // Unrelated locations with stock checks and follow-ups for other products.
        for (int i = 0; i < 40; i++)
        {
            Guid shop = Guid.NewGuid();
            Guid call = Check(db, shop, Now.AddHours(-2), 4, product: otherProduct);
            Check(db, shop, Now.AddHours(-1), 6, call, otherProduct);
        }

        // Locations with only zero or null readings for neverStockedProduct.
        Check(db, Guid.NewGuid(), Now, 0, product: neverStockedProduct);
        Check(db, Guid.NewGuid(), Now, null, product: neverStockedProduct);

        // Active impact for _product: 2 stocked locations (one via follow-up from 0 -> 2), 1 recent accepted, 2 open.
        Check(db, Guid.NewGuid(), Now, 3);
        Guid promotedShop = Guid.NewGuid();
        Guid zeroCall = Check(db, promotedShop, Now.AddHours(-2), 0);
        Check(db, promotedShop, Now.AddHours(-1), 2, zeroCall);
        Order(db, _product).Accept(Now.AddDays(-5));
        Order(db, _product);
        Order(db, _product).Hold("Check stock", "office", Now);
        await db.SaveChangesAsync();

        Assert.Equal(new ProductRetirementImpact(2, 1, 2, 30),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None));
        Assert.Equal(new ProductRetirementImpact(0, 0, 0, 30),
            await ProductRetirementImpact.ReadAsync(db, neverStockedProduct, Now, 30, CancellationToken.None));
    }

    [Fact]
    public async Task Should_UseTargetedIndexSeeks_When_ReadingImpactOverHistoricalData()
    {
        await using var seed = await OrderingTestSupport.MigratedAsync(sql, nameof(ProductRetirementImpactTests));
        Guid otherProduct = Guid.NewGuid();

        // Populate enough historical orders and unrelated stock checks that table scans are far more expensive than seeks.
        for (int i = 0; i < 400; i++)
        {
            DateTimeOffset accepted = Now.AddDays(-(40 + i));
            Order(seed, i % 10 == 0 ? _product : otherProduct, accepted.AddDays(-2), accepted.AddDays(-1)).Accept(accepted);
        }
        for (int i = 0; i < 400; i++)
        {
            Guid shop = Guid.NewGuid();
            Guid original = Check(seed, shop, Now.AddHours(-3), 5, product: otherProduct);
            Check(seed, shop, Now.AddHours(-2), 3, original, otherProduct);
        }

        // Target product has 1 stocked location (with a follow-up chain), 2 recent accepted orders, and 2 open orders.
        Guid targetShop = Guid.NewGuid();
        Guid targetOriginal = Check(seed, targetShop, Now.AddHours(-2), 1);
        Check(seed, targetShop, Now.AddHours(-1), 2, targetOriginal);
        Order(seed, _product).Accept(Now.AddDays(-2));
        Order(seed, _product).Accept(Now.AddDays(-10));
        Order(seed, _product);
        Order(seed, _product).Hold("Review", "office", Now);
        await seed.SaveChangesAsync();

        await seed.Database.ExecuteSqlRawAsync("""
            UPDATE STATISTICS [Orders] WITH FULLSCAN;
            UPDATE STATISTICS [ReceivedWork] WITH FULLSCAN;
            UPDATE STATISTICS [ReceivedCalls] WITH FULLSCAN;
            UPDATE STATISTICS [ReceivedCallStockEntries] WITH FULLSCAN;
            """);

        var capture = new QueryCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(seed.Database.GetConnectionString())
            .AddInterceptors(capture)
            .Options);

        ProductRetirementImpact impact = await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None);
        Assert.Equal(new ProductRetirementImpact(1, 2, 2, 30), impact);

        List<XDocument> plans = [];
        await using var conn = new SqlConnection(seed.Database.GetConnectionString());
        await conn.OpenAsync();
        await using (var on = new SqlCommand("SET STATISTICS XML ON;", conn))
            await on.ExecuteNonQueryAsync();
        foreach (CapturedQuery query in capture.Queries)
        {
            await using var cmd = new SqlCommand(query.Sql, conn);
            foreach ((string name, object value, System.Data.DbType dbType, int size) in query.Parameters)
            {
                var param = cmd.CreateParameter();
                param.ParameterName = name;
                param.Value = value;
                param.DbType = dbType;
                if (size > 0) param.Size = size;
                cmd.Parameters.Add(param);
            }
            await using var reader = await cmd.ExecuteReaderAsync();
            do
            {
                if (reader.FieldCount == 1 && reader.GetName(0).StartsWith("Microsoft SQL Server", StringComparison.Ordinal))
                {
                    while (await reader.ReadAsync())
                        plans.Add(XDocument.Parse(reader.GetString(0)));
                }
            } while (await reader.NextResultAsync());
        }
        Assert.NotEmpty(plans);

        static bool HasIndexSeek(IEnumerable<XDocument> docs, string indexName) =>
            docs.SelectMany(doc => doc.Descendants())
                .Where(el => el.Name.LocalName == "RelOp" && (string?)el.Attribute("PhysicalOp") == "Index Seek")
                .SelectMany(el => el.Descendants().Where(child => child.Name.LocalName == "Object"))
                .Any(obj => string.Equals((string?)obj.Attribute("Index"), $"[{indexName}]", StringComparison.OrdinalIgnoreCase));

        static bool HasTableOrClusteredScan(IEnumerable<XDocument> docs, string tableName) =>
            docs.SelectMany(doc => doc.Descendants())
                .Where(el => el.Name.LocalName == "RelOp" && ((string?)el.Attribute("PhysicalOp") is "Clustered Index Scan" or "Table Scan"))
                .SelectMany(el => el.Descendants().Where(child => child.Name.LocalName == "Object"))
                .Any(obj => string.Equals((string?)obj.Attribute("Table"), $"[{tableName}]", StringComparison.OrdinalIgnoreCase));

        Assert.True(HasIndexSeek(plans, "IX_Orders_Status_AcceptedUtc"), "Expected Index Seek on IX_Orders_Status_AcceptedUtc.");
        Assert.True(HasIndexSeek(plans, "IX_ReceivedCallStockEntries_ProductId_Count"), "Expected Index Seek on IX_ReceivedCallStockEntries_ProductId_Count.");
        Assert.True(HasIndexSeek(plans, "IX_ReceivedCalls_FollowUpOf"), "Expected Index Seek on IX_ReceivedCalls_FollowUpOf.");
        Assert.False(HasTableOrClusteredScan(plans, "Orders"), "Did not expect full scan on Orders.");
        Assert.False(HasTableOrClusteredScan(plans, "ReceivedWork"), "Did not expect full scan on ReceivedWork.");
        Assert.False(HasTableOrClusteredScan(plans, "ReceivedCallStockEntries"), "Did not expect full scan on ReceivedCallStockEntries.");
    }

    private Guid Check(OrderingDbContext db, Guid shop, DateTimeOffset saved, decimal? count, Guid? parent = null, Guid? product = null)
    {
        TabletCall call = new(CallContract.Schema, CallContract.CurrentVersion, Guid.NewGuid(), shop, "colm",
            DateOnly.FromDateTime(saved.UtcDateTime), saved, CallChannel.InPerson, new("1.2", saved),
            StockEntries: [new(product ?? _product, "SPF30", "SPF30 Sun Lotion 200ml", "Each", count)], FollowUpOf: parent);
        db.ReceivedWork.Add(ReceivedWork.Create(call.Id, ReceivedWorkKind.Call, "colm", Now, new string('a', 64),
            JsonSerializer.Serialize(call, CallJsonContext.Default.TabletCall)));
        db.Calls.Add(ReceivedCall.From(call, Now));
        return call.Id;
    }

    private static ReceivedOrder Order(OrderingDbContext db, Guid product, DateTimeOffset? received = null, DateTimeOffset? due = null)
    {
        TabletOrder order = OrderingTestSupport.Order(Guid.NewGuid(), (1m, "Each"), (2m, "Each"));
        order = order with { Lines = [.. order.Lines.Select(line => line with { ProductId = product })] };
        DateTimeOffset receivedAt = received ?? Now.AddDays(-32);
        db.ReceivedWork.Add(ReceivedWork.Create(order.Id, ReceivedWorkKind.Order, "colm", receivedAt, new string('b', 64),
            JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder)));
        ReceivedOrder row = ReceivedOrder.Pending(order, receivedAt, due ?? Now.AddDays(-31));
        db.Orders.Add(row);
        return row;
    }

    private sealed record CapturedQuery(string Sql, (string Name, object Value, System.Data.DbType DbType, int Size)[] Parameters);

    private sealed class QueryCaptureInterceptor : DbCommandInterceptor
    {
        public List<CapturedQuery> Queries { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Queries.Add(new(command.CommandText, [.. command.Parameters.Cast<DbParameter>()
                .Select(p => (p.ParameterName, p.Value ?? DBNull.Value, p.DbType, p.Size))]));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
