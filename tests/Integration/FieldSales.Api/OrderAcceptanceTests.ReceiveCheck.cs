using FieldSales.Api.Ordering;
using FieldSales.Api.TabletSync;
using FieldSales.Calls.Contracts;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// Upload snapshot check, for orders received before it existed: they have no ReceiveCheckedUtc, so the cut-off judges them
// before accepting. Whatever the check would have refused or held at receipt is held for head office instead of released.
public sealed partial class OrderAcceptanceTests
{
    // A check that answers as scripted and records what it was asked.
    private sealed class ScriptedCheck(CapturedWorkVerdict verdict) : ICapturedWorkCheck
    {
        public List<(string Rep, Guid Order)> Orders { get; } = [];

        public Task<CapturedWorkVerdict> CheckOrderAsync(string repSubject, TabletOrder order, CancellationToken ct)
        {
            Orders.Add((repSubject, order.Id));
            return Task.FromResult(verdict);
        }

        public Task<CapturedWorkVerdict> CheckCallAsync(string repSubject, TabletCall call, CancellationToken ct) =>
            throw new InvalidOperationException("Acceptance never judges a Call.");
    }

    // An order received before the upload check existed: it carries no record of having been judged.
    private static async Task<(OrderingDbContext Db, FakeTimeProvider Clock, Guid Id)> ReceivedBeforeTheCheckAsync(SqlServerFixture sql)
    {
        OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        await db.Orders.ExecuteUpdateAsync(set => set.SetProperty(order => order.ReceiveCheckedUtc, (DateTimeOffset?)null));
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        return (db, clock, id);
    }

    [Fact]
    public async Task Should_JudgeAtTheCutOffAndAccept_When_AnOrderReceivedBeforeTheCheckPasses()
    {
        (OrderingDbContext db, FakeTimeProvider clock, Guid id) = await ReceivedBeforeTheCheckAsync(sql);
        await using OrderingDbContext disposing = db;
        ScriptedCheck check = new(CapturedWorkVerdict.Passed);

        OrderAcceptanceRun run = await OrderingTestSupport.AcceptDueAsync(db, clock, check: check);

        Assert.Equal(new OrderAcceptanceRun(0, 1, 0, 0), run);
        Assert.Equal([("colm", id)], check.Orders);
        ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal((OrderLifecycleStatus.Accepted, Utc("2026-12-10T16:00:00Z")), (order.Status, order.ReceiveCheckedUtc!.Value));
        Assert.Equal(1, await db.ReleaseRequests.CountAsync());
    }

    [Theory]
    [InlineData(CapturedWorkOutcome.Held, "The price on P-1 isn't one the rep's snapshot offered this shop.", "")]
    [InlineData(CapturedWorkOutcome.Refused, "The order is for a Location that wasn't in the rep's snapshot.",
        " Reject it unless the rep was entitled to it.")]
    public async Task Should_HoldInsteadOfReleasing_When_AnOrderReceivedBeforeTheCheckFailsIt(CapturedWorkOutcome outcome, string detail,
        string advice)
    {
        (OrderingDbContext db, FakeTimeProvider clock, Guid id) = await ReceivedBeforeTheCheckAsync(sql);
        await using OrderingDbContext disposing = db;

        OrderAcceptanceRun run = await OrderingTestSupport.AcceptDueAsync(db, clock, check: new ScriptedCheck(new(outcome, detail)));

        Assert.Equal(new OrderAcceptanceRun(0, 0, 0, 0, Held: 1), run);
        ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal((OrderLifecycleStatus.Held, ReceivedOrder.CutOffCheckActor, Utc("2026-12-10T16:00:00Z"), (DateTimeOffset?)null),
            (order.Status, order.HeldBy, order.HeldUtc!.Value, order.AcceptedUtc));
        Assert.Equal($"Held at its cut-off. {detail} It was received before uploads were checked against the rep's snapshot.{advice}",
            order.HoldNote);
        Assert.Equal(Utc("2026-12-10T16:00:00Z"), order.ReceiveCheckedUtc);
        OrderLifecycleEvent step = await db.OrderLifecycleEvents.AsNoTracking().Where(item => item.OrderId == id)
            .OrderBy(item => item.Sequence).LastAsync();
        Assert.Equal((2, OrderLifecycleStatus.Pending, OrderLifecycleStatus.Held, OrderLifecycleCause.ReceiveCheck),
            (step.Sequence, step.FromStatus, step.ToStatus, step.Cause));
        Assert.Equal(0, await db.ReleaseRequests.CountAsync());

        // Held, it is head office's to decide: later runs leave it alone.
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(new OrderAcceptanceRun(0, 0, 0, 0), await OrderingTestSupport.AcceptDueAsync(db, clock, check: new ScriptedCheck(CapturedWorkVerdict.Passed)));
    }

    [Fact]
    public async Task Should_NotJudgeAgain_When_TheOrderWasCheckedAsItWasReceived()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        await OrderingTestSupport.ReceiveAsync(db, Guid.NewGuid(), clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        ScriptedCheck check = new(CapturedWorkVerdict.Refused("Never asked."));

        OrderAcceptanceRun run = await OrderingTestSupport.AcceptDueAsync(db, clock, check: check);

        Assert.Equal(new OrderAcceptanceRun(0, 1, 0, 0), run);
        Assert.Empty(check.Orders);
        Assert.Equal(Utc("2026-12-10T12:00:00Z"), (await db.Orders.AsNoTracking().SingleAsync()).ReceiveCheckedUtc);
    }

    [Fact]
    public async Task Should_HoldUncheckedOrderAndFailCheckedOrder_When_AvailabilityReadFails()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid uncheckedId = Guid.NewGuid(), checkedId = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, uncheckedId, clock, acceptance: true);
        await OrderingTestSupport.ReceiveAsync(db, checkedId, clock, acceptance: true);
        await db.Orders.Where(order => order.Id == uncheckedId)
            .ExecuteUpdateAsync(set => set.SetProperty(order => order.ReceiveCheckedUtc, (DateTimeOffset?)null));
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        OrderAcceptanceRun run = await OrderingTestSupport.AcceptDueAsync(db, clock,
            availability: new FailingAvailability(new InvalidOperationException("Catalogue offline.")),
            check: new ScriptedCheck(CapturedWorkVerdict.Held("Price not in snapshot.")));

        Assert.Equal(new OrderAcceptanceRun(0, 0, 0, 1, Held: 1), run);
        Dictionary<Guid, OrderLifecycleStatus> statuses = await db.Orders.AsNoTracking()
            .ToDictionaryAsync(order => order.Id, order => order.Status);
        Assert.Equal(OrderLifecycleStatus.Held, statuses[uncheckedId]);
        Assert.Equal(OrderLifecycleStatus.Pending, statuses[checkedId]);
    }

    private sealed class FailingAvailability(Exception error) : IOrderProductAvailability
    {
        public Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAsync(IReadOnlyCollection<Guid> products,
            CancellationToken ct) =>
            Task.FromException<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>>(error);
    }
}
