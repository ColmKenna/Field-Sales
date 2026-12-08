using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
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

    /// <summary>Another context on the same catalog, as a second API instance would have.</summary>
    public static OrderingDbContext Another(OrderingDbContext db) =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(db.Database.GetConnectionString()).Options);

    /// <summary>A Ready to Send order for colm, by default with one line of 12 Each.</summary>
    public static TabletOrder Order(Guid id, params (decimal Quantity, string Unit)[] lines)
    {
        (decimal Quantity, string Unit)[] wanted = lines.Length > 0 ? lines : [(12m, "Each")];
        Guid location = Guid.NewGuid();
        return new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, location, location, "colm",
            new DateOnly(2026, 12, 7), null, Morning, [.. wanted.Select((line, index) => new OrderLine(Guid.NewGuid(), Guid.NewGuid(),
                $"P-{index + 1}", $"Product {index + 1}", line.Quantity, line.Unit,
                new OrderLinePrice(8.95m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                    [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 8.95m, true)]), Morning))]);
    }

    public static Task<ReceiveResult> ReceiveAsync(OrderingDbContext db, Guid id, TimeProvider? clock = null,
        OrderCutOffSchedule? schedule = null, bool acceptance = false, TabletOrder? order = null)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(order ?? Order(id), OrderJsonContext.Default.TabletOrder);
        TabletWorkReceiver receiver = new(db, clock ?? TimeProvider.System, schedule ?? Company,
            Options.Create(new OrderAcceptanceOptions { Enabled = acceptance }));
        return receiver.ReceiveOrderAsync(id, "colm", body, CancellationToken.None);
    }

    /// <summary>One acceptance run at the clock's time, against the company schedule, in its own context as the job's
    /// scope would be.</summary>
    public static async Task<OrderAcceptanceRun> AcceptDueAsync(OrderingDbContext db, TimeProvider clock, int newLocationOrders = 3)
    {
        await using OrderingDbContext own = Another(db);
        return await new OrderAcceptance(own, Company, Annotations(own, newLocationOrders), clock, NullLogger<OrderAcceptance>.Instance)
            .RunAsync(CancellationToken.None);
    }

    /// <summary>The shipped annotators over <paramref name="db"/>, as the API registers them (T-7.4.1).</summary>
    public static OrderAnnotations Annotations(OrderingDbContext db, int newLocationOrders = 3) =>
        new([new NewLocationAnnotator(db, Options.Create(new OrderAnnotationOptions { NewLocationOrders = newLocationOrders })),
            new RepFlaggedAnnotator()],
            NullLogger<OrderAnnotations>.Instance);
}
