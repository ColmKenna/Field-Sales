using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// WI-072 (T-7.3.1): despatches against the stored order (HO-US-004 S1–S3), append-only history and two despatches at once.
// Orders are accepted at Thursday 8 Oct's 16:00 cut-off (15:00 UTC in Irish summer time).
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class OrderDespatchTests(SqlServerFixture sql)
{
    private const string Owner = "OrderDespatch";
    private static readonly DateOnly Oct12 = new(2026, 10, 12);
    private static readonly DateOnly Oct19 = new(2026, 10, 19);

    [Fact] // S1
    public async Task Should_LeaveEveryLineSentAndTheOrderAllSent_When_AllSixLinesAreDespatchedInFull()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        (Guid id, TabletOrder order) = await AcceptedAsync(db, 36, 12, 24, 6, 48, 10);
        FakeTimeProvider clock = new(Utc("2026-10-12T09:00:00Z"));

        OrderDespatchState before = (await Despatches(db, clock).ReadAsync(id, default))!;
        OrderDespatchResult result = await Despatches(db, clock).RecordAsync(id,
            new DespatchEntry(before.Today, [.. before.Fulfilment.Lines.Select(line => (line.Line.Id, line.Outstanding))]),
            OrderDespatchSource.HeadOffice, "niamh", default);

        Assert.Equal((Oct12, new DateOnly(2026, 10, 8), OrderFulfilmentState.NotSent), (before.Today, before.AcceptedOn!.Value, before.Fulfilment.State));
        Assert.Equal(OrderDespatchOutcome.Made, result.Outcome);
        OrderDespatchState after = (await Despatches(db, clock).ReadAsync(id, default))!;
        Assert.Equal(OrderFulfilmentState.AllSent, after.Fulfilment.State);
        Assert.All(after.Fulfilment.Lines, line => Assert.Equal((0m, Oct12), (line.Outstanding, Assert.Single(line.Sent).On)));
        Assert.Equal(order.Lines.Select(line => line.Quantity), after.Fulfilment.Lines.Select(line => line.TotalSent));
        OrderDespatch saved = await db.Despatches.AsNoTracking().Include(despatch => despatch.Lines).SingleAsync(despatch => despatch.OrderId == id);
        Assert.Equal((1, OrderDespatchSource.HeadOffice, "niamh", Utc("2026-10-12T09:00:00Z"), 6),
            (saved.Number, saved.Source, saved.RecordedBy, saved.RecordedUtc, saved.Lines.Count));
        Assert.Equal(OrderLifecycleStatus.Accepted, await db.Orders.Where(item => item.Id == id).Select(item => item.Status).SingleAsync());
    }

    [Fact] // S2
    public async Task Should_Leave12OutstandingAndTheOrderPartlySent_When_SPF30Sends24Of36()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        (Guid id, TabletOrder order) = await AcceptedAsync(db, 36, 12);
        FakeTimeProvider clock = new(Utc("2026-10-12T09:00:00Z"));

        Assert.Equal(OrderDespatchOutcome.Made, (await Despatches(db, clock).RecordAsync(id,
            new DespatchEntry(Oct12, [(order.Lines[0].Id, 24), (order.Lines[1].Id, 12)]), OrderDespatchSource.HeadOffice, "niamh", default)).Outcome);

        OrderDespatchState state = (await Despatches(db, clock).ReadAsync(id, default))!;
        Assert.Equal(OrderFulfilmentState.PartlySent, state.Fulfilment.State);
        Assert.Equal([new SentQuantity(Oct12, 24)], state.Fulfilment.Lines[0].Sent);
        Assert.Equal(12m, state.Fulfilment.Lines[0].Outstanding);
    }

    [Fact] // S3 and history kept: the second despatch is added, the first is untouched
    public async Task Should_KeepTheFirstDespatchAndAddTheSecond_When_TheRemaining12AreRecorded()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        (Guid id, TabletOrder order) = await AcceptedAsync(db, 36, 12);
        Guid spf30 = order.Lines[0].Id;
        await Despatches(db, new FakeTimeProvider(Utc("2026-10-12T09:00:00Z"))).RecordAsync(id,
            new DespatchEntry(Oct12, [(spf30, 24), (order.Lines[1].Id, 12)]), OrderDespatchSource.HeadOffice, "niamh", default);
        FakeTimeProvider clock = new(Utc("2026-10-19T09:00:00Z"));

        OrderDespatchResult second = await Despatches(db, clock).RecordAsync(id, new DespatchEntry(Oct19, [(spf30, 12)]),
            OrderDespatchSource.HeadOffice, "orla", default);

        Assert.Equal(OrderDespatchOutcome.Made, second.Outcome);
        OrderDespatchState state = (await Despatches(db, clock).ReadAsync(id, default))!;
        Assert.Equal(OrderFulfilmentState.AllSent, state.Fulfilment.State);
        Assert.Equal([new SentQuantity(Oct12, 24), new SentQuantity(Oct19, 12)], state.Fulfilment.Lines[0].Sent);
        var saved = await db.Despatches.AsNoTracking().Where(despatch => despatch.OrderId == id).OrderBy(despatch => despatch.Number)
            .Select(despatch => new { despatch.Number, despatch.DespatchedOn, despatch.RecordedBy, Lines = despatch.Lines.Count }).ToArrayAsync();
        Assert.Equal([(1, Oct12, "niamh", 2), (2, Oct19, "orla", 1)],
            saved.Select(despatch => (despatch.Number, despatch.DespatchedOn, despatch.RecordedBy!, despatch.Lines)));
    }

    [Fact]
    public async Task Should_RefuseToChangeOrRemoveADespatch_When_SomethingTriesTo()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        (Guid id, TabletOrder order) = await AcceptedAsync(db, 36);
        await Despatches(db, new FakeTimeProvider(Utc("2026-10-12T09:00:00Z"))).RecordAsync(id,
            new DespatchEntry(Oct12, [(order.Lines[0].Id, 24)]), OrderDespatchSource.HeadOffice, "niamh", default);

        var line = await Assert.ThrowsAsync<SqlException>(() => db.DespatchLines.Where(item => item.OrderId == id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Quantity, 36m)));
        var removeLine = await Assert.ThrowsAsync<SqlException>(() => db.DespatchLines.Where(item => item.OrderId == id).ExecuteDeleteAsync());
        var despatch = await Assert.ThrowsAsync<SqlException>(() => db.Despatches.Where(item => item.OrderId == id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.DespatchedOn, Oct19)));
        var remove = await Assert.ThrowsAsync<SqlException>(() => db.Despatches.Where(item => item.OrderId == id).ExecuteDeleteAsync());

        Assert.Equal((51072, 51072, 51072, 51072), (line.Number, removeLine.Number, despatch.Number, remove.Number));
        Assert.Equal((24m, Oct12), (await db.DespatchLines.Where(item => item.OrderId == id).Select(item => item.Quantity).SingleAsync(),
            await db.Despatches.Where(item => item.OrderId == id).Select(item => item.DespatchedOn).SingleAsync()));
    }

    [Fact] // Outstanding never goes below zero
    public async Task Should_SaveExactlyOne_When_TwoDespatchesForTheFullOutstandingRace()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-10-12T09:00:00Z"));
        for (int attempt = 0; attempt < 20; attempt++)
        {
            (Guid id, TabletOrder order) = await AcceptedAsync(db, 36);
            DespatchEntry everything = new(Oct12, [(order.Lines[0].Id, 36)]);

            OrderDespatchResult[] results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                await using OrderingDbContext own = OrderingTestSupport.Another(db);
                return await new OrderDespatches(own, OrderingTestSupport.Company, clock, NullLogger<OrderDespatches>.Instance)
                    .RecordAsync(id, everything, OrderDespatchSource.HeadOffice, "niamh", default);
            })));

            Assert.Equal(1, results.Count(result => result.Outcome == OrderDespatchOutcome.Made));
            // The loser either lost the save (Changed) or read the first despatch already saved and was refused.
            Assert.Contains(results, result => result.Outcome is OrderDespatchOutcome.Changed or OrderDespatchOutcome.Invalid);
            Assert.Equal(36m, await db.DespatchLines.Where(line => line.OrderId == id).SumAsync(line => line.Quantity));
        }
    }

    [Fact]
    public async Task Should_RefuseTheDespatch_When_TheOrderIsPendingHeldOrRejected()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-10-08T10:00:00Z"));
        Guid pending = Guid.NewGuid(), held = Guid.NewGuid(), rejected = Guid.NewGuid();
        foreach (Guid id in new[] { pending, held, rejected }) await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        await using (OrderingDbContext own = OrderingTestSupport.Another(db))
        {
            OrderDecisions decisions = new(own, OrderingTestSupport.Annotations(own), clock, NullLogger<OrderDecisions>.Instance);
            await decisions.HoldAsync(held, "Credit stop", "niamh", default);
            await decisions.RejectAsync(rejected, "Account on hold", "niamh", default);
        }

        foreach (Guid id in new[] { pending, held, rejected })
        {
            OrderDespatchState state = (await Despatches(db, clock).ReadAsync(id, default))!;
            OrderDespatchResult result = await Despatches(db, clock).RecordAsync(id,
                new DespatchEntry(state.Today, [(state.Fulfilment.Lines[0].Line.Id, 1)]), OrderDespatchSource.HeadOffice, "niamh", default);
            Assert.Equal(OrderDespatchOutcome.NotAllowed, result.Outcome);
        }
        Assert.Equal(OrderDespatchOutcome.Missing, (await Despatches(db, clock).RecordAsync(Guid.NewGuid(),
            new DespatchEntry(Oct12, [(Guid.NewGuid(), 1)]), OrderDespatchSource.HeadOffice, "niamh", default)).Outcome);
        Assert.Equal(0, await db.Despatches.CountAsync(despatch => despatch.OrderId == pending || despatch.OrderId == held || despatch.OrderId == rejected));
    }

    /// <summary>An order with a line per quantity, received on Thu 8 Oct and accepted at its 16:00 cut-off.</summary>
    private static async Task<(Guid Id, TabletOrder Order)> AcceptedAsync(OrderingDbContext db, params decimal[] quantities)
    {
        Guid id = Guid.NewGuid();
        TabletOrder order = OrderingTestSupport.Order(id, [.. quantities.Select(quantity => (quantity, "Each"))]);
        FakeTimeProvider clock = new(Utc("2026-10-08T10:00:00Z"));
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true, order: order);
        clock.SetUtcNow(Utc("2026-10-08T15:00:00Z"));
        await OrderingTestSupport.AcceptDueAsync(db, clock);
        Assert.Equal(OrderLifecycleStatus.Accepted, await db.Orders.AsNoTracking().Where(item => item.Id == id).Select(item => item.Status).SingleAsync());
        return (id, order);
    }

    private static OrderDespatches Despatches(OrderingDbContext db, TimeProvider clock) =>
        new(db, OrderingTestSupport.Company, clock, NullLogger<OrderDespatches>.Instance);

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
