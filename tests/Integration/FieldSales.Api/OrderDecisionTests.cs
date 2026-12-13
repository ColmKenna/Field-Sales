using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// WI-070 (T-7.2.1): head office's hand decisions against the stored lifecycle and the acceptance job. Agreed scenarios H1, H4,
// H5, R1 and L1. Times are Dublin, which is UTC+0 in December; Thursday's cut-off is 16:00.
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class OrderDecisionTests(SqlServerFixture sql)
{
    private const string Owner = "OrderDecision";
    private const string Note = "Credit stop - check with accounts";

    [Fact] // H1
    public async Task Should_NotAcceptTheOrderAtItsCutOff_When_HeadOfficeHeldItAt2pm()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);

        clock.SetUtcNow(Utc("2026-12-10T14:00:00Z"));
        Assert.Equal(OrderDecisionOutcome.Made, await DecideAsync(db, clock, decisions => decisions.HoldAsync(id, Note, "niamh", default)));
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        OrderAcceptanceRun run = await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal(new OrderAcceptanceRun(0, 0, 0, 0), run);
        ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync(item => item.Id == id);
        Assert.Equal((OrderLifecycleStatus.Held, Note, "niamh", Utc("2026-12-10T14:00:00Z"), (DateTimeOffset?)null),
            (order.Status, order.HoldNote, order.HeldBy, order.HeldUtc!.Value, order.AcceptedUtc));
        Assert.Equal([(1, OrderLifecycleStatus.Pending, OrderLifecycleCause.TabletUpload, (string?)null),
                (2, OrderLifecycleStatus.Held, OrderLifecycleCause.HeadOffice, "niamh")],
            await StepsAsync(db, id));
        Assert.Equal(0, await db.ReleaseRequests.CountAsync());
    }

    [Fact] // H4 (Q3): the order's state decides, not the clock
    public async Task Should_HoldTheOrder_When_ItsCutOffTimeHasPassedButTheJobHasNotAcceptedIt()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid(), accepted = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        await OrderingTestSupport.ReceiveAsync(db, accepted, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        Assert.Equal(OrderDecisionOutcome.Made, await DecideAsync(db, clock, decisions => decisions.HoldAsync(id, Note, "niamh", default)));
        await OrderingTestSupport.AcceptDueAsync(db, clock);

        clock.SetUtcNow(Utc("2026-12-10T16:00:01Z"));
        OrderDecisionOutcome late = await DecideAsync(db, clock, decisions => decisions.HoldAsync(accepted, Note, "niamh", default));

        Assert.Equal(OrderDecisionOutcome.NotAllowed, late);
        Assert.Equal(OrderLifecycleStatus.Held, await StatusAsync(db, id));
        Assert.Equal(OrderLifecycleStatus.Accepted, await StatusAsync(db, accepted));
    }

    [Fact] // H5: Hold and the acceptance job, at once, never both
    public async Task Should_NeverAcceptAHeldOrder_When_HoldAndTheCutOffRaceForTheSameOrder()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid[] ids = [.. Enumerable.Range(0, 50).Select(_ => Guid.NewGuid())];

        // One order at a time, so each run of the job has exactly one due order to race the hold for.
        Dictionary<Guid, OrderDecisionOutcome> holds = [];
        foreach (Guid id in ids)
        {
            FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
            await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
            clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
            Task<OrderDecisionOutcome> holding = Task.Run(() => DecideAsync(db, clock, decisions => decisions.HoldAsync(id, Note, "niamh", default)));
            Task<OrderAcceptanceRun> accepting = Task.Run(() => OrderingTestSupport.AcceptDueAsync(db, clock));
            await Task.WhenAll(holding, accepting);
            holds[id] = await holding;
        }

        var orders = await db.Orders.AsNoTracking().Where(order => ids.Contains(order.Id))
            .Select(order => new { order.Id, order.Status, order.HoldNote, order.AcceptedUtc }).ToDictionaryAsync(order => order.Id);
        Guid[] released = [.. await db.ReleaseRequests.AsNoTracking().Select(request => request.OrderId).ToArrayAsync()];
        var acceptedSteps = await db.OrderLifecycleEvents.AsNoTracking().Where(step => step.ToStatus == OrderLifecycleStatus.Accepted)
            .GroupBy(step => step.OrderId).Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.Key, group => group.Count);
        foreach (Guid id in ids)
        {
            var order = orders[id];
            if (holds[id] == OrderDecisionOutcome.Made)
            {
                Assert.Equal((OrderLifecycleStatus.Held, Note, (DateTimeOffset?)null), (order.Status, order.HoldNote, order.AcceptedUtc));
                Assert.DoesNotContain(id, released);
                Assert.False(acceptedSteps.ContainsKey(id));
            }
            else
            {
                Assert.Contains(holds[id], new[] { OrderDecisionOutcome.NotAllowed, OrderDecisionOutcome.Changed });
                Assert.Equal((OrderLifecycleStatus.Accepted, (string?)null), (order.Status, order.HoldNote));
                Assert.Equal(1, released.Count(item => item == id));
                Assert.Equal(1, acceptedSteps[id]);
            }
        }
    }

    [Fact] // R1
    public async Task Should_EndTheOrderWithoutAcceptingOrReleasingIt_When_HeadOfficeRejectsItBeforeTheCutOff()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid pending = Guid.NewGuid(), held = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, pending, clock, acceptance: true);
        await OrderingTestSupport.ReceiveAsync(db, held, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T14:00:00Z"));
        await DecideAsync(db, clock, decisions => decisions.HoldAsync(held, Note, "niamh", default));

        Assert.Equal(OrderDecisionOutcome.Made, await DecideAsync(db, clock, decisions => decisions.RejectAsync(pending, "Account on hold", "niamh", default)));
        Assert.Equal(OrderDecisionOutcome.Made, await DecideAsync(db, clock, decisions => decisions.RejectAsync(held, "Account on hold", "orla", default)));
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal((OrderLifecycleStatus.Rejected, OrderLifecycleStatus.Rejected), (await StatusAsync(db, pending), await StatusAsync(db, held)));
        Assert.Equal(0, await db.ReleaseRequests.CountAsync());
        Assert.Equal((3, OrderLifecycleStatus.Rejected, OrderLifecycleCause.HeadOffice, (string?)"orla"), (await StepsAsync(db, held))[^1]);
        Assert.Equal(OrderDecisionOutcome.NotAllowed, await DecideAsync(db, clock, decisions => decisions.RejectAsync(pending, "Again", "niamh", default)));
    }

    [Fact] // L1 and L2
    public async Task Should_AcceptAtOnceWithOneStepAndOneReleaseDueNow_When_AHeldOrderIsReleased()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid(), pending = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        await OrderingTestSupport.ReceiveAsync(db, pending, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T14:00:00Z"));
        await DecideAsync(db, clock, decisions => decisions.HoldAsync(id, Note, "niamh", default));

        clock.SetUtcNow(Utc("2026-12-10T14:30:00Z"));
        OrderDecisionOutcome released = await DecideAsync(db, clock, decisions => decisions.ReleaseAsync(id, "orla", default));
        OrderDecisionOutcome notHeld = await DecideAsync(db, clock, decisions => decisions.ReleaseAsync(pending, "orla", default));
        OrderDecisionOutcome missing = await DecideAsync(db, clock, decisions => decisions.ReleaseAsync(Guid.NewGuid(), "orla", default));

        Assert.Equal((OrderDecisionOutcome.Made, OrderDecisionOutcome.NotAllowed, OrderDecisionOutcome.Missing), (released, notHeld, missing));
        ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync(item => item.Id == id);
        Assert.Equal((OrderLifecycleStatus.Accepted, Utc("2026-12-10T14:30:00Z"), Note), (order.Status, order.AcceptedUtc!.Value, order.HoldNote));
        Assert.Equal((3, OrderLifecycleStatus.Accepted, OrderLifecycleCause.HeadOffice, (string?)"orla"), (await StepsAsync(db, id))[^1]);
        OrderReleaseRequest request = await db.ReleaseRequests.AsNoTracking().SingleAsync();
        Assert.Equal((id, OrderReleaseStatus.Pending, Utc("2026-12-10T14:30:00Z")), (request.OrderId, request.Status, request.NextAttemptUtc));
        // The cut-off later finds nothing more to do for it.
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        Assert.Equal(new OrderAcceptanceRun(0, 1, 0, 0), await OrderingTestSupport.AcceptDueAsync(db, clock));
        Assert.Equal(2, await db.ReleaseRequests.CountAsync());
    }

    // WI-080 characterisation C4: before T-8.4.1 releasing a held order sends every captured line, even one whose product head
    // office retired while it was held. WI-080 increment 3 replaces this with scenario 5 (D4).
    [Fact]
    public async Task Should_ReleaseEveryCapturedLine_When_AHeldOrdersProductWasRetired()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid();
        TabletOrder captured = await OrderingTestSupport.OnProductsAsync(catalogue, OrderingTestSupport.Order(id, (12m, "Each"), (6m, "Each")));
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true, order: captured);
        clock.SetUtcNow(Utc("2026-12-10T14:00:00Z"));
        await DecideAsync(db, clock, decisions => decisions.HoldAsync(id, Note, "niamh", default));
        await OrderingTestSupport.SetAvailabilityAsync(catalogue, captured.Lines[0].ProductId, ProductAvailabilityState.Unavailable);

        clock.SetUtcNow(Utc("2026-12-10T14:30:00Z"));
        OrderDecisionOutcome released = await DecideAsync(db, clock, decisions => decisions.ReleaseAsync(id, "orla", default));

        Assert.Equal(OrderDecisionOutcome.Made, released);
        Assert.Equal(captured.Lines.Select(line => line.Id), await OrderingTestSupport.ReleasedLineIdsAsync(db, id));
    }

    // In its own context, as each API request has.
    private static async Task<OrderDecisionOutcome> DecideAsync(OrderingDbContext db, TimeProvider clock,
        Func<OrderDecisions, Task<OrderDecisionOutcome>> decide)
    {
        await using OrderingDbContext own = OrderingTestSupport.Another(db);
        return await decide(new OrderDecisions(own, OrderingTestSupport.Annotations(own), clock, NullLogger<OrderDecisions>.Instance));
    }

    private static async Task<OrderLifecycleStatus> StatusAsync(OrderingDbContext db, Guid id) =>
        await db.Orders.AsNoTracking().Where(order => order.Id == id).Select(order => order.Status).SingleAsync();

    private static async Task<(int, OrderLifecycleStatus, OrderLifecycleCause, string?)[]> StepsAsync(OrderingDbContext db, Guid id) =>
        [.. (await db.OrderLifecycleEvents.AsNoTracking().Where(step => step.OrderId == id).OrderBy(step => step.Sequence).ToArrayAsync())
            .Select(step => (step.Sequence, step.ToStatus, step.Cause, step.Actor))];

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
