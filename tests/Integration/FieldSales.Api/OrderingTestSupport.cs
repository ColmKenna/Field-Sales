using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Tests;

// WI-067: orders received straight through TabletWorkReceiver into a fresh Ordering catalog, with the clock, cut-off
// schedule and acceptance switch under the test's control.
internal static class OrderingTestSupport
{
    public static readonly OrderSnapshotRef Morning = new("1.2", new DateTimeOffset(2026, 10, 1, 6, 42, 0, TimeSpan.Zero));
    public static readonly TimeZoneInfo Dublin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");

    /// <summary>The approved company schedule: Monday to Thursday 16:00, Friday 13:00, Dublin time.</summary>
    public static readonly OrderCutOffSchedule Company = Schedule(
        (DayOfWeek.Monday, 16), (DayOfWeek.Tuesday, 16), (DayOfWeek.Wednesday, 16), (DayOfWeek.Thursday, 16), (DayOfWeek.Friday, 13));

    public static OrderCutOffSchedule Schedule(params (DayOfWeek Day, int Hour)[] days) =>
        new(Dublin, days.ToDictionary(day => day.Day, day => new TimeOnly(day.Hour, 0)));

    public static async Task<OrderingDbContext> MigratedAsync(SqlServerFixture sql, string owner)
    {
        OrderingDbContext db = Create(sql, owner);
        await db.Database.MigrateAsync();
        return db;
    }

    public static OrderingDbContext Create(SqlServerFixture sql, string owner) =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(sql.CreateConnectionString(owner)).Options);

    /// <summary>A Ready to Send order for colm with one line of 12 Each.</summary>
    public static TabletOrder Order(Guid id)
    {
        OrderLine line = new(Guid.NewGuid(), Guid.NewGuid(), "VD-1000", "Vitamin D 1000IU 90s", 12m, "Each",
            new OrderLinePrice(8.95m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 8.95m, true)]), Morning);
        Guid location = Guid.NewGuid();
        return new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, location, location, "colm",
            new DateOnly(2026, 12, 7), null, Morning, [line]);
    }

    public static Task<ReceiveResult> ReceiveAsync(OrderingDbContext db, Guid id, TimeProvider? clock = null,
        OrderCutOffSchedule? schedule = null, bool acceptance = false)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(Order(id), OrderJsonContext.Default.TabletOrder);
        TabletWorkReceiver receiver = new(db, clock ?? TimeProvider.System, schedule ?? Company,
            Options.Create(new OrderAcceptanceOptions { Enabled = acceptance }));
        return receiver.ReceiveOrderAsync(id, "colm", body, CancellationToken.None);
    }
}
