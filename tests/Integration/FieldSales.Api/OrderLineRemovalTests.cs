using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

/// <summary>WI-080 (T-8.4.1, HO-US-008 S3) agreed scenarios 1–10: when an order is accepted at its cut-off, or released from hold, a
/// line whose product is gone for good is removed with its reason and the rest of the order is accepted and released. Orders are
/// received at noon on Thursday 10 December and fall due at its 16:00 cut-off (Dublin is UTC+0 in December).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class OrderLineRemovalTests(SqlServerFixture sql)
{
    private const string Owner = "OrderLineRemoval";
    private static readonly DateTimeOffset Noon = Utc("2026-12-10T12:00:00Z");
    private static readonly DateTimeOffset CutOff = Utc("2026-12-10T16:00:00Z");

    [Fact] // 1, S3
    public async Task Should_RemoveTheLineWithItsReasonAndAcceptTheRest_When_AProductWasRetiredAfterCapture()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m, 24m);
        await SetAsync(catalogue, order.Lines[1], ProductAvailabilityState.Unavailable);

        OrderAcceptanceRun run = await AcceptAsync(db, catalogue);

        Assert.Equal(new OrderAcceptanceRun(0, 1, 0, 0), run);
        Assert.Equal((OrderLifecycleStatus.Accepted, (DateTimeOffset?)CutOff), await StateAsync(db, order.Id));
        OrderRemovedLine removed = Assert.Single(await RemovedAsync(db, order.Id));
        Assert.Equal((order.Lines[1].Id, order.Lines[1].ProductId, NotOrderableReason.Retired, "no longer available", CutOff),
            (removed.LineId, removed.ProductId, removed.Reason, removed.ReasonText, removed.RemovedUtc));
    }

    [Fact] // 2, D3
    public async Task Should_LeaveTheRemovedLineOutOfTheRelease_When_ALineIsRemoved()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m, 24m);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Unavailable);
        await SetAsync(catalogue, order.Lines[2], ProductAvailabilityState.Unavailable);

        await AcceptAsync(db, catalogue);

        Assert.Equal([order.Lines[1].Id], await OrderingTestSupport.ReleasedLineIdsAsync(db, order.Id));
    }

    [Fact] // 3, D1 (MI-46)
    public async Task Should_KeepAndReleaseTheLine_When_TheProductIsTemporarilyUnavailableAtTheCutOff()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.TemporarilyUnavailable);

        await AcceptAsync(db, catalogue);

        Assert.Empty(await RemovedAsync(db, order.Id));
        Assert.Equal(order.Lines.Select(line => line.Id), await OrderingTestSupport.ReleasedLineIdsAsync(db, order.Id));
    }

    [Fact] // 4, D2
    public async Task Should_AcceptWithNothingToSend_When_EveryLineIsRemoved()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m);
        foreach (OrderLine line in order.Lines) await SetAsync(catalogue, line, ProductAvailabilityState.Unavailable);

        OrderAcceptanceRun run = await AcceptAsync(db, catalogue);

        Assert.Equal(new OrderAcceptanceRun(0, 1, 0, 0), run);
        Assert.Equal((OrderLifecycleStatus.Accepted, (DateTimeOffset?)CutOff), await StateAsync(db, order.Id));
        Assert.Equal(1, await db.OrderLifecycleEvents.CountAsync(step => step.OrderId == order.Id && step.ToStatus == OrderLifecycleStatus.Accepted));
        Assert.Equal(order.Lines.Select(line => line.Id).Order(), (await RemovedAsync(db, order.Id)).Select(line => line.LineId).Order());
        Assert.False(await db.ReleaseRequests.AnyAsync(request => request.OrderId == order.Id));
    }

    [Fact] // 5, D4
    public async Task Should_RemoveTheLineAtRelease_When_AHeldOrdersProductWasRetired()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m);
        FakeTimeProvider clock = new(Utc("2026-12-10T14:00:00Z"));
        Assert.Equal(OrderDecisionOutcome.Made, await DecideAsync(db, catalogue, clock, decisions => decisions.HoldAsync(order.Id, "Credit stop", "niamh", default)));
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Unavailable);

        // The cut-off passes while it is held: nothing is accepted, so nothing is removed yet.
        await AcceptAsync(db, catalogue);
        Assert.Empty(await RemovedAsync(db, order.Id));
        clock.SetUtcNow(Utc("2026-12-10T16:30:00Z"));
        OrderDecisionOutcome released = await DecideAsync(db, catalogue, clock, decisions => decisions.ReleaseAsync(order.Id, "orla", default));

        Assert.Equal(OrderDecisionOutcome.Made, released);
        OrderRemovedLine removed = Assert.Single(await RemovedAsync(db, order.Id));
        Assert.Equal((order.Lines[0].Id, Utc("2026-12-10T16:30:00Z")), (removed.LineId, removed.RemovedUtc));
        Assert.Equal([order.Lines[1].Id], await OrderingTestSupport.ReleasedLineIdsAsync(db, order.Id));
    }

    [Fact] // 6: lines are judged at the cut-off, not when the product changed
    public async Task Should_RemoveNothing_When_TheProductWasReinstatedBeforeTheCutOff()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Unavailable);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Active);

        await AcceptAsync(db, catalogue);

        Assert.Empty(await RemovedAsync(db, order.Id));
        Assert.Equal(order.Lines.Select(line => line.Id), await OrderingTestSupport.ReleasedLineIdsAsync(db, order.Id));
    }

    [Fact] // 7, D8
    public async Task Should_StayPendingAndRetry_When_AvailabilityCannotBeRead()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Unavailable);
        // A catalog that was never created: every read fails as it would while the Catalogue database is down.
        await using CatalogueDbContext unreachable = new(new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseSqlServer(sql.CreateConnectionString(Owner)).Options);

        OrderAcceptanceRun failed = await OrderingTestSupport.AcceptDueAsync(db, new FakeTimeProvider(CutOff),
            availability: OrderingTestSupport.Availability(unreachable));

        Assert.Equal(new OrderAcceptanceRun(0, 0, 0, 1), failed);
        Assert.Equal((OrderLifecycleStatus.Pending, (DateTimeOffset?)null), await StateAsync(db, order.Id));
        Assert.Empty(await RemovedAsync(db, order.Id));
        Assert.False(await db.ReleaseRequests.AnyAsync(request => request.OrderId == order.Id));
        Assert.Equal(1, await db.OrderLifecycleEvents.CountAsync(step => step.OrderId == order.Id));

        Assert.Equal(1, (await AcceptAsync(db, catalogue, Utc("2026-12-10T16:01:00Z"))).Accepted);
        Assert.Equal([order.Lines[1].Id], await OrderingTestSupport.ReleasedLineIdsAsync(db, order.Id));
    }

    [Fact] // 8, D9
    public async Task Should_KeepTheLine_When_TheCatalogueDoesNotKnowTheProduct()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder known = await CapturedAsync(catalogue, 12m, 6m);
        TabletOrder order = known with { Lines = [known.Lines[0], known.Lines[1] with { ProductId = Guid.NewGuid() }] };
        await ReceiveAsync(db, order);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Unavailable);

        await AcceptAsync(db, catalogue);

        Assert.Equal([order.Lines[0].Id], (await RemovedAsync(db, order.Id)).Select(line => line.LineId));
        Assert.Equal([order.Lines[1].Id], await OrderingTestSupport.ReleasedLineIdsAsync(db, order.Id));
    }

    [Fact] // 9, D5 and increment 5: the rep has not yet told the customer about any removed line
    public async Task Should_RecordEachRemovedLineAsNotYetTold_When_LinesAreRemoved()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m, 24m);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Unavailable);
        await SetAsync(catalogue, order.Lines[2], ProductAvailabilityState.Unavailable);

        await AcceptAsync(db, catalogue);

        OrderRemovedLine[] removed = await RemovedAsync(db, order.Id);
        Assert.Equal(new[] { order.Lines[0].Id, order.Lines[2].Id }.Order(), removed.Select(line => line.LineId).Order());
        Assert.All(removed, line => Assert.Equal(((DateTimeOffset?)null, CutOff, "no longer available"), (line.ToldUtc, line.RemovedUtc, line.ReasonText)));
    }

    [Fact] // D5: a removed line is kept as recorded; only ToldUtc changes (WI-081)
    public async Task Should_RefuseToRemoveOrRewordARemovedLine_When_SomethingTriesTo()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder order = await ReceivedAsync(db, catalogue, 12m, 6m);
        await SetAsync(catalogue, order.Lines[0], ProductAvailabilityState.Unavailable);
        await AcceptAsync(db, catalogue);
        IQueryable<OrderRemovedLine> removed = db.OrderRemovedLines.Where(line => line.OrderId == order.Id);

        SqlException remove = await Assert.ThrowsAsync<SqlException>(() => removed.ExecuteDeleteAsync());
        SqlException reword = await Assert.ThrowsAsync<SqlException>(() =>
            removed.ExecuteUpdateAsync(set => set.SetProperty(line => line.ReasonText, "out of stock")));
        int told = await removed.ExecuteUpdateAsync(set => set.SetProperty(line => line.ToldUtc, Utc("2026-12-11T09:00:00Z")));

        Assert.Equal((51074, 51074, 1), (remove.Number, reword.Number, told));
        OrderRemovedLine kept = await removed.AsNoTracking().SingleAsync();
        Assert.Equal(("no longer available", (DateTimeOffset?)Utc("2026-12-11T09:00:00Z")), (kept.ReasonText, kept.ToldUtc));
    }

    [Fact] // 10: overlapping runs record each removal once
    public async Task Should_RecordTheRemovalOnce_When_AcceptanceRunsOverlap()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        TabletOrder[] orders = new TabletOrder[5];
        for (int index = 0; index < orders.Length; index++)
        {
            orders[index] = await ReceivedAsync(db, catalogue, 12m, 6m);
            await SetAsync(catalogue, orders[index].Lines[1], ProductAvailabilityState.Unavailable);
        }
        IOrderProductAvailability availability = OrderingTestSupport.Availability(catalogue);

        // Four API instances run at once, each in its own contexts.
        OrderAcceptanceRun[] runs = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => OrderingTestSupport.AcceptDueAsync(db, new FakeTimeProvider(CutOff), availability: availability)));

        Assert.Equal((5, 0), (runs.Sum(run => run.Accepted), runs.Sum(run => run.Failed)));
        Assert.Equal(orders.Select(order => order.Lines[1].Id).Order(),
            (await db.OrderRemovedLines.AsNoTracking().Select(line => line.LineId).ToArrayAsync()).Order());
        Assert.Equal(5, await db.ReleaseRequests.CountAsync());
    }

    // An order with one line per quantity, on fresh Active products, not yet received.
    private static async Task<TabletOrder> CapturedAsync(CatalogueDbContext catalogue, params decimal[] quantities) =>
        await OrderingTestSupport.OnProductsAsync(catalogue,
            OrderingTestSupport.Order(Guid.NewGuid(), [.. quantities.Select(quantity => (quantity, "Each"))]));

    private static Task ReceiveAsync(OrderingDbContext db, TabletOrder order) =>
        OrderingTestSupport.ReceiveAsync(db, order.Id, new FakeTimeProvider(Noon), acceptance: true, order: order);

    private static async Task<TabletOrder> ReceivedAsync(OrderingDbContext db, CatalogueDbContext catalogue, params decimal[] quantities)
    {
        TabletOrder order = await CapturedAsync(catalogue, quantities);
        await ReceiveAsync(db, order);
        return order;
    }

    private static Task SetAsync(CatalogueDbContext catalogue, OrderLine line, ProductAvailabilityState state) =>
        OrderingTestSupport.SetAvailabilityAsync(catalogue, line.ProductId, state);

    private static Task<OrderAcceptanceRun> AcceptAsync(OrderingDbContext db, CatalogueDbContext catalogue, DateTimeOffset? at = null) =>
        OrderingTestSupport.AcceptDueAsync(db, new FakeTimeProvider(at ?? CutOff), availability: OrderingTestSupport.Availability(catalogue));

    private static async Task<OrderDecisionOutcome> DecideAsync(OrderingDbContext db, CatalogueDbContext catalogue, TimeProvider clock,
        Func<OrderDecisions, Task<OrderDecisionOutcome>> decide)
    {
        await using OrderingDbContext own = OrderingTestSupport.Another(db);
        return await decide(OrderingTestSupport.Decisions(own, clock, OrderingTestSupport.Availability(catalogue)));
    }

    private static async Task<(OrderLifecycleStatus, DateTimeOffset?)> StateAsync(OrderingDbContext db, Guid id)
    {
        var state = await db.Orders.AsNoTracking().Where(order => order.Id == id).Select(order => new { order.Status, order.AcceptedUtc }).SingleAsync();
        return (state.Status, state.AcceptedUtc);
    }

    private static Task<OrderRemovedLine[]> RemovedAsync(OrderingDbContext db, Guid order) =>
        db.OrderRemovedLines.AsNoTracking().Where(line => line.OrderId == order).ToArrayAsync();

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
