using System.Text.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Api.TabletSync;
using FieldSales.Calls.Contracts;
using FieldSales.Catalogue.Contracts;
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
            Options.Create(new OrderAcceptanceOptions { Enabled = acceptance }), PassingCapturedWorkCheck.Instance);
        return receiver.ReceiveOrderAsync(id, "colm", body, CancellationToken.None);
    }

    /// <summary>One acceptance run at the clock's time, against the company schedule, in its own context as the job's
    /// scope would be. Availability comes from <paramref name="availability"/>, or the catalogue knows none of the products.</summary>
    public static async Task<OrderAcceptanceRun> AcceptDueAsync(OrderingDbContext db, TimeProvider clock, int newLocationOrders = 3,
        IOrderProductAvailability? availability = null, ICapturedWorkCheck? check = null)
    {
        await using OrderingDbContext own = Another(db);
        return await new OrderAcceptance(own, Company, Records(own, availability, newLocationOrders), check ?? PassingCapturedWorkCheck.Instance,
            clock, NullLogger<OrderAcceptance>.Instance).RunAsync(CancellationToken.None);
    }

    /// <summary>Head office's decisions over <paramref name="own"/>, with availability as for <see cref="AcceptDueAsync"/>.</summary>
    public static OrderDecisions Decisions(OrderingDbContext own, TimeProvider clock, IOrderProductAvailability? availability = null) =>
        new(own, Records(own, availability), clock, NullLogger<OrderDecisions>.Instance);

    /// <summary>What is recorded with an acceptance over <paramref name="db"/> (T-8.4.1).</summary>
    public static OrderAcceptanceRecords Records(OrderingDbContext db, IOrderProductAvailability? availability = null, int newLocationOrders = 3) =>
        new(db, availability ?? new UnknownProducts(), Annotations(db, newLocationOrders), NullLogger<OrderAcceptanceRecords>.Instance);

    /// <summary>The shipped annotators over <paramref name="db"/>, as the API registers them (T-7.4.1).</summary>
    public static OrderAnnotations Annotations(OrderingDbContext db, int newLocationOrders = 3) =>
        new([new NewLocationAnnotator(db, Options.Create(new OrderAnnotationOptions { NewLocationOrders = newLocationOrders })),
            new RepFlaggedAnnotator()],
            NullLogger<OrderAnnotations>.Instance);

    /// <summary>A fresh Catalogue catalog, for orders whose products' availability matters (WI-080).</summary>
    public static async Task<CatalogueDbContext> CatalogueAsync(SqlServerFixture sql, string owner)
    {
        CatalogueDbContext catalogue = new(new DbContextOptionsBuilder<CatalogueDbContext>().UseSqlServer(sql.CreateConnectionString(owner)).Options);
        await catalogue.Database.MigrateAsync();
        return catalogue;
    }

    /// <summary>Saves an Active product in <paramref name="catalogue"/> for each line of <paramref name="order"/> and returns the
    /// order with its lines on those products. Names and codes are made unique, so several orders can share one catalogue.</summary>
    public static async Task<TabletOrder> OnProductsAsync(CatalogueDbContext catalogue, TabletOrder order)
    {
        string batch = Guid.NewGuid().ToString("N")[..8];
        Category suncare = new CategoryTree([]).Add($"Suncare {batch}");
        Product[] products = [.. order.Lines.Select(line =>
            Product.Create($"{line.ProductCode}-{batch}", line.ProductName, suncare.Id, line.Price.Amount, new DateOnly(2026, 9, 1)))];
        catalogue.Categories.Add(suncare);
        catalogue.Products.AddRange(products);
        await catalogue.SaveChangesAsync();
        return order with { Lines = [.. order.Lines.Zip(products, (line, product) => line with { ProductId = product.Id })] };
    }

    /// <summary>Head office changes the product's availability, for instance retiring it (WI-076, WI-077).</summary>
    public static Task SetAvailabilityAsync(CatalogueDbContext catalogue, Guid product, ProductAvailabilityState state) =>
        catalogue.Products.Where(item => item.Id == product).ExecuteUpdateAsync(set => set.SetProperty(item => item.AvailabilityState, state));

    /// <summary>The API's catalogue reader on <paramref name="catalogue"/>'s catalog. Each read has its own context, as each
    /// acceptance scope has, so overlapping runs can share it.</summary>
    public static IOrderProductAvailability Availability(CatalogueDbContext catalogue) =>
        new OwnContextAvailability(catalogue.Database.GetConnectionString()!);

    /// <summary>The captured line ids the order's warehouse release carries.</summary>
    public static async Task<Guid[]> ReleasedLineIdsAsync(OrderingDbContext db, Guid order)
    {
        string body = await db.ReleaseRequests.AsNoTracking().Where(request => request.OrderId == order).Select(request => request.Body).SingleAsync();
        return [.. JsonSerializer.Deserialize(body, WarehouseJsonContext.Default.WarehouseRelease)!.Lines.Select(line => line.LineId)];
    }

    /// <summary>A catalogue that knows none of the products, so every line is kept (WI-080 D9). Orders whose products' availability
    /// doesn't matter to the test are accepted against it.</summary>
    private sealed class UnknownProducts : IOrderProductAvailability
    {
        public Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAsync(IReadOnlyCollection<Guid> products, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>>(new Dictionary<Guid, ProductAvailabilityFacts>());
    }

    private sealed class OwnContextAvailability(string connectionString) : IOrderProductAvailability
    {
        public async Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAsync(IReadOnlyCollection<Guid> products, CancellationToken ct)
        {
            await using CatalogueDbContext catalogue = new(new DbContextOptionsBuilder<CatalogueDbContext>().UseSqlServer(connectionString).Options);
            return await new CatalogueOrderProductAvailability(catalogue).ReadAsync(products, ct);
        }
    }
}

/// <summary>Passes every item (upload snapshot check): for tests about what happens once work is received, whose orders and
/// Calls name no Location or product a served snapshot holds. The check itself is tested in <c>CapturedWorkCheckTests</c>.</summary>
public sealed class PassingCapturedWorkCheck : ICapturedWorkCheck
{
    public static PassingCapturedWorkCheck Instance { get; } = new();
    public Task<CapturedWorkVerdict> CheckOrderAsync(string repSubject, TabletOrder order, CancellationToken ct) =>
        Task.FromResult(CapturedWorkVerdict.Passed);
    public Task<CapturedWorkVerdict> CheckCallAsync(string repSubject, TabletCall call, CancellationToken ct) =>
        Task.FromResult(CapturedWorkVerdict.Passed);
}
