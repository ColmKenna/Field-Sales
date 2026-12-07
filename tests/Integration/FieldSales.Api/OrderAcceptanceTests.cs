using FieldSales.Api.Ordering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 4: orders are accepted at their cut-off. Times are Dublin, which is UTC+0 in December.
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class OrderAcceptanceTests(SqlServerFixture sql)
{
    private const string Owner = "OrderAcceptance";

    [Fact]
    public async Task Should_FixTheCutOffAtFirstReceipt_When_AcceptanceIsOn()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T15:59:00Z"));
        Guid id = Guid.NewGuid();

        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:30:00Z"));
        Assert.Equal(ReceiveOutcome.AlreadyReceived, (await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true)).Outcome);

        ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal((OrderLifecycleStatus.Pending, Utc("2026-12-10T16:00:00Z"), (DateTimeOffset?)null),
            (order.Status, order.DueUtc!.Value, order.AcceptedUtc));
    }

    [Fact]
    public async Task Should_LeaveTheCutOffUnset_When_AcceptanceIsOff()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);

        await OrderingTestSupport.ReceiveAsync(db, Guid.NewGuid(), new FakeTimeProvider(Utc("2026-12-10T15:59:00Z")));

        Assert.Null((await db.Orders.AsNoTracking().SingleAsync()).DueUtc);
    }

    [Fact] // S5
    public async Task Should_KeepEachOrdersCutOff_When_ThursdaysTimeChangesBetweenTwoReceipts()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        OrderCutOffSchedule changed = OrderingTestSupport.Schedule((DayOfWeek.Thursday, 17), (DayOfWeek.Friday, 13));

        await OrderingTestSupport.ReceiveAsync(db, first, clock, acceptance: true);
        clock.Advance(TimeSpan.FromMinutes(30));
        await OrderingTestSupport.ReceiveAsync(db, second, clock, changed, acceptance: true);

        Dictionary<Guid, DateTimeOffset?> due = await db.Orders.AsNoTracking().ToDictionaryAsync(order => order.Id, order => order.DueUtc);
        Assert.Equal((Utc("2026-12-10T16:00:00Z"), Utc("2026-12-10T17:00:00Z")), (due[first]!.Value, due[second]!.Value));
    }

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
