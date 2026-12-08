using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// WI-073 (T-7.4.1), WI-074 (T-7.4.2): notes recorded at acceptance through the real acceptance job and release (HO-US-002 S2, BR-NEW-001
// "Annotate"). Orders are received on Thursday 8 Oct and accepted at its 16:00 cut-off (15:00 UTC in Irish summer time).
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class OrderAnnotationTests(SqlServerFixture sql)
{
    private const string Owner = "OrderAnnotation";
    private static readonly DateTimeOffset Morning = Utc("2026-10-08T10:00:00Z");
    private static readonly DateTimeOffset CutOff = Utc("2026-10-08T15:00:00Z");

    [Fact] // S2
    public async Task Should_AnnotateNewLocation2ndOrder_When_WalshsShopHas1AcceptedOrder()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid walshs = Guid.NewGuid();
        await AcceptAsync(db, walshs);

        Guid next = await AcceptAsync(db, walshs);

        Assert.Equal(["New location — 2nd order"], await NotesAsync(db, next));
        OrderAnnotation note = await db.OrderAnnotations.AsNoTracking().SingleAsync(item => item.OrderId == next);
        Assert.Equal((1, NewLocationAnnotator.Kind, OrderAnnotationRank.NewLocation, CutOff), (note.Position, note.Kind, note.Rank, note.RecordedUtc));
    }

    [Fact]
    public async Task Should_AnnotateNewLocation1stOrder_When_TheLocationHasNoAcceptedOrders()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);

        Guid first = await AcceptAsync(db, Guid.NewGuid());

        Assert.Equal(["New location — 1st order"], await NotesAsync(db, first));
    }

    [Fact]
    public async Task Should_NotAnnotate_When_TheLocationHas3AcceptedOrders()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid location = Guid.NewGuid();
        Guid[] orders = [await AcceptAsync(db, location), await AcceptAsync(db, location), await AcceptAsync(db, location)];

        Guid fourth = await AcceptAsync(db, location);

        Assert.Equal(["New location — 3rd order"], await NotesAsync(db, orders[2]));
        Assert.Empty(await NotesAsync(db, fourth));
        Assert.Equal(["New location — 1st order"], await NotesAsync(db, orders[0]));
    }

    [Fact]
    public async Task Should_NotCountRejectedHeldOrPendingOrders_When_NumberingTheOrder()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid location = Guid.NewGuid();
        FakeTimeProvider clock = new(Morning);
        Guid target = await ReceiveAsync(db, location, clock), held = await ReceiveAsync(db, location, clock), rejected = await ReceiveAsync(db, location, clock);
        await DecideAsync(db, clock, decisions => decisions.HoldAsync(held, "Credit stop", "niamh", default));
        await DecideAsync(db, clock, decisions => decisions.RejectAsync(rejected, "Account on hold", "niamh", default));
        clock.SetUtcNow(CutOff.AddMinutes(30));
        Guid pending = await ReceiveAsync(db, location, clock); // After the cut-off, so it waits for tomorrow's.

        await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal(OrderLifecycleStatus.Pending, await StatusAsync(db, pending));
        Assert.Equal(["New location — 1st order"], await NotesAsync(db, target));
        Assert.Empty(await db.OrderAnnotations.Where(note => note.OrderId == held || note.OrderId == rejected || note.OrderId == pending).ToArrayAsync());
    }

    [Fact]
    public async Task Should_Number1stAnd2nd_When_TwoOrdersForOneLocationAreAcceptedInTheSameRun()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid location = Guid.NewGuid();
        FakeTimeProvider clock = new(Morning);
        Guid one = await ReceiveAsync(db, location, clock), two = await ReceiveAsync(db, location, clock);
        clock.SetUtcNow(CutOff);

        Assert.Equal(2, (await OrderingTestSupport.AcceptDueAsync(db, clock)).Accepted);

        Assert.Equal(["New location — 1st order", "New location — 2nd order"],
            (await NotesAsync(db, one)).Concat(await NotesAsync(db, two)).Order());
    }

    [Fact] // Q5
    public async Task Should_AnnotateAtRelease_When_HeadOfficeReleasesAHeldOrder()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid location = Guid.NewGuid();
        await AcceptAsync(db, location);
        FakeTimeProvider clock = new(Morning);
        Guid held = await ReceiveAsync(db, location, clock);
        await DecideAsync(db, clock, decisions => decisions.HoldAsync(held, "Credit stop", "niamh", default));
        clock.SetUtcNow(Morning.AddHours(1));

        Assert.Equal(OrderDecisionOutcome.Made, await DecideAsync(db, clock, decisions => decisions.ReleaseAsync(held, "niamh", default)));

        Assert.Equal(["New location — 2nd order"], await NotesAsync(db, held));
        Assert.Equal(Morning.AddHours(1), (await db.OrderAnnotations.AsNoTracking().SingleAsync(note => note.OrderId == held)).RecordedUtc);
    }

    [Fact] // An annotation never stops, holds or changes an order
    public async Task Should_NotChangeTheOrderOrItsRelease_When_ItIsAnnotated()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);

        Guid annotated = await AcceptAsync(db, Guid.NewGuid());
        Guid plain = await AcceptAsync(db, Guid.NewGuid(), newLocationOrders: 0);

        Assert.Single(await NotesAsync(db, annotated));
        Assert.Empty(await NotesAsync(db, plain));
        foreach (Guid id in new[] { annotated, plain })
        {
            ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync(item => item.Id == id);
            Assert.Equal((OrderLifecycleStatus.Accepted, (DateTimeOffset?)CutOff), (order.Status, order.AcceptedUtc));
            Assert.Equal(2, await db.OrderLifecycleEvents.CountAsync(step => step.OrderId == id));
            OrderReleaseRequest release = await db.ReleaseRequests.AsNoTracking().SingleAsync(item => item.OrderId == id);
            Assert.DoesNotContain("New location", release.Body);
        }
    }

    [Fact] // Recorded once, never recalculated
    public async Task Should_RefuseToChangeOrRemoveAnAnnotation_When_SomethingTriesTo()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid location = Guid.NewGuid();
        Guid first = await AcceptAsync(db, location);

        var change = await Assert.ThrowsAsync<SqlException>(() => db.OrderAnnotations.Where(note => note.OrderId == first)
            .ExecuteUpdateAsync(set => set.SetProperty(note => note.Text, "Changed")));
        var remove = await Assert.ThrowsAsync<SqlException>(() => db.OrderAnnotations.Where(note => note.OrderId == first).ExecuteDeleteAsync());
        await AcceptAsync(db, location);

        Assert.Equal((51073, 51073), (change.Number, remove.Number));
        Assert.Equal(["New location — 1st order"], await NotesAsync(db, first));
    }

    // ---- WI-074 (T-7.4.2): Rep-flagged, beside New location and in rank order (S1 as notes, D5) ----

    [Fact]
    public async Task Should_AnnotateRepFlaggedWithTheNote_When_AFlaggedOrderIsAccepted()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);

        Guid flagged = await AcceptAsync(db, Guid.NewGuid(), flag: new OrderRepFlag("Check with Mary about the Christmas order"));

        Assert.Equal(["Rep-flagged — Check with Mary about the Christmas order", "New location — 1st order"], await NotesAsync(db, flagged));
        OrderAnnotation note = await db.OrderAnnotations.AsNoTracking().SingleAsync(item => item.OrderId == flagged && item.Position == 1);
        Assert.Equal((RepFlaggedAnnotator.Kind, OrderAnnotationRank.RepFlagged), (note.Kind, note.Rank));
        // D7: the note is for head office only; the warehouse release carries the lines, never the flag.
        string release = await db.ReleaseRequests.AsNoTracking().Where(item => item.OrderId == flagged).Select(item => item.Body).SingleAsync();
        Assert.DoesNotContain("Mary", release);
        Assert.DoesNotContain("flag", release, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_AnnotateRepFlagged_When_TheFlagHasNoNote()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);

        Guid flagged = await AcceptAsync(db, Guid.NewGuid(), newLocationOrders: 0, flag: new OrderRepFlag(null));

        Assert.Equal(["Rep-flagged"], await NotesAsync(db, flagged));
    }

    [Fact]
    public async Task Should_NotAnnotate_When_TheOrderIsNotFlagged()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);

        Guid plain = await AcceptAsync(db, Guid.NewGuid(), newLocationOrders: 0);

        Assert.Empty(await NotesAsync(db, plain));
        Assert.Equal(OrderLifecycleStatus.Accepted, await StatusAsync(db, plain));
    }

    [Fact] // Q5 for a flagged order: a release records the flag too, and the flag changes nothing about the release.
    public async Task Should_AnnotateRepFlaggedAtRelease_When_HeadOfficeReleasesAFlaggedHeldOrder()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Morning);
        Guid held = await ReceiveAsync(db, Guid.NewGuid(), clock, new OrderRepFlag("Check with Mary"));
        await DecideAsync(db, clock, decisions => decisions.HoldAsync(held, "Credit stop", "niamh", default));

        Assert.Equal(OrderDecisionOutcome.Made, await DecideAsync(db, clock, decisions => decisions.ReleaseAsync(held, "niamh", default)));

        Assert.Equal(["Rep-flagged — Check with Mary", "New location — 1st order"], await NotesAsync(db, held));
    }

    /// <summary>An order for <paramref name="location"/>, received on the morning of 8 Oct and accepted at its cut-off.</summary>
    private static async Task<Guid> AcceptAsync(OrderingDbContext db, Guid location, int newLocationOrders = 3, OrderRepFlag? flag = null)
    {
        FakeTimeProvider clock = new(Morning);
        Guid id = await ReceiveAsync(db, location, clock, flag);
        clock.SetUtcNow(CutOff);
        await OrderingTestSupport.AcceptDueAsync(db, clock, newLocationOrders);
        Assert.Equal(OrderLifecycleStatus.Accepted, await StatusAsync(db, id));
        return id;
    }

    private static async Task<Guid> ReceiveAsync(OrderingDbContext db, Guid location, TimeProvider clock, OrderRepFlag? flag = null)
    {
        Guid id = Guid.NewGuid();
        TabletOrder order = OrderingTestSupport.Order(id) with { LocationId = location, OrderedById = location, Flag = flag };
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true, order: order);
        return id;
    }

    private static async Task<OrderDecisionOutcome> DecideAsync(OrderingDbContext db, TimeProvider clock,
        Func<OrderDecisions, Task<OrderDecisionOutcome>> decide)
    {
        await using OrderingDbContext own = OrderingTestSupport.Another(db);
        return await decide(new OrderDecisions(own, OrderingTestSupport.Annotations(own), clock, NullLogger<OrderDecisions>.Instance));
    }

    private static Task<string[]> NotesAsync(OrderingDbContext db, Guid id) =>
        db.OrderAnnotations.AsNoTracking().Where(note => note.OrderId == id).OrderBy(note => note.Position).Select(note => note.Text).ToArrayAsync();

    private static Task<OrderLifecycleStatus> StatusAsync(OrderingDbContext db, Guid id) =>
        db.Orders.AsNoTracking().Where(item => item.Id == id).Select(item => item.Status).SingleAsync();

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
