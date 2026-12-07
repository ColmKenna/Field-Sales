using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 1: the order lifecycle audit is append-only and arrives without inventing history.
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class OrderLifecyclePersistenceTests(SqlServerFixture sql)
{
    private const string Predecessor = "20261105210001_AddCompetitorNotesToReceivedCalls";
    private static readonly OrderSnapshotRef Morning = OrderingTestSupport.Morning;

    [Fact]
    public async Task Should_RefuseUpdatesAndDeletes_When_AnythingTriesToChangeALifecycleEvent()
    {
        await using OrderingDbContext db = await MigratedAsync();
        Guid id = Guid.NewGuid();
        Assert.Equal(ReceiveOutcome.Received, (await ReceiveAsync(db, id)).Outcome);

        var update = await Assert.ThrowsAsync<SqlException>(() => db.OrderLifecycleEvents.Where(item => item.OrderId == id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.ToStatus, OrderLifecycleStatus.Accepted)));
        var delete = await Assert.ThrowsAsync<SqlException>(() => db.OrderLifecycleEvents.Where(item => item.OrderId == id).ExecuteDeleteAsync());
        var direct = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [OrderLifecycleEvents] SET [Cause] = {"Changed"} WHERE [OrderId] = {id}"));

        Assert.Equal((51067, 51067, 51067), (update.Number, delete.Number, direct.Number));
        OrderLifecycleEvent kept = Assert.Single(await db.OrderLifecycleEvents.AsNoTracking().ToArrayAsync());
        Assert.Equal((OrderLifecycleStatus.Pending, OrderLifecycleCause.TabletUpload), (kept.ToStatus, kept.Cause));
    }

    [Fact]
    public async Task Should_KeepExistingOrdersWithoutInventingHistory_When_UpgradingFromThePreviousSchema()
    {
        await using OrderingDbContext db = Create();
        await db.GetService<IMigrator>().MigrateAsync(Predecessor);
        // An order received before the audit existed, written with the predecessor's columns only.
        Guid earlier = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [ReceivedWork] ([Id], [Kind], [RepSubject], [ReceivedUtc], [ContentSha256], [Body], [ResentWithChangesCount])
            VALUES ({earlier}, 'Order', 'colm', {new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)}, {new string('a', 64)}, {"{}"}, 0);
            INSERT INTO [Orders] ([Id], [Status], [LocationId], [OrderedById], [CapturingRep], [TakenOn], [SnapshotVersion],
                [SnapshotBuiltUtc], [ReceivedUtc])
            VALUES ({earlier}, 'Pending', {Guid.NewGuid()}, {Guid.NewGuid()}, 'colm', {new DateOnly(2026, 12, 1)}, '1.2',
                {Morning.BuiltUtc}, {new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)});
            """);

        await db.Database.MigrateAsync();

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(OrderLifecycleStatus.Pending, (await db.Orders.AsNoTracking().SingleAsync(order => order.Id == earlier)).Status);
        Assert.Empty(await db.OrderLifecycleEvents.AsNoTracking().ToArrayAsync());
        Guid later = Guid.NewGuid();
        Assert.Equal(ReceiveOutcome.Received, (await ReceiveAsync(db, later)).Outcome);
        Assert.Equal(later, Assert.Single(await db.OrderLifecycleEvents.AsNoTracking().ToArrayAsync()).OrderId);
    }

    private OrderingDbContext Create() => OrderingTestSupport.Create(sql, "OrderLifecycle");

    private Task<OrderingDbContext> MigratedAsync() => OrderingTestSupport.MigratedAsync(sql, "OrderLifecycle");

    private static Task<ReceiveResult> ReceiveAsync(OrderingDbContext db, Guid id) => OrderingTestSupport.ReceiveAsync(db, id);
}
