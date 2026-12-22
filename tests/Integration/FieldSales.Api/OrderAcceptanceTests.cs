using System.Text;
using System.Text.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Api.TabletSync;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 4: orders are accepted at their cut-off. Times are Dublin, which is UTC+0 in December.
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed partial class OrderAcceptanceTests(SqlServerFixture sql)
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

    [Fact] // A1
    public async Task Should_AcceptAndSaveOneWholeRelease_When_AnOrderWithoutFlagsReachesItsCutOff()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid();
        TabletOrder captured = OrderingTestSupport.Order(id, (12m, "Each"), (2.5m, "kg"));
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true, order: captured);
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        OrderAcceptanceRun run = await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal(new OrderAcceptanceRun(0, 1, 0, 0), run);
        ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal((OrderLifecycleStatus.Accepted, Utc("2026-12-10T16:00:00Z"), Utc("2026-12-10T16:00:00Z")),
            (order.Status, order.DueUtc!.Value, order.AcceptedUtc!.Value));
        OrderLifecycleEvent accepted = (await db.OrderLifecycleEvents.AsNoTracking().OrderBy(step => step.Sequence).ToArrayAsync())[^1];
        Assert.Equal((2, (OrderLifecycleStatus?)OrderLifecycleStatus.Pending, OrderLifecycleStatus.Accepted, OrderLifecycleCause.CutOff,
                Utc("2026-12-10T16:00:00Z")),
            (accepted.Sequence, accepted.FromStatus, accepted.ToStatus, accepted.Cause, accepted.OccurredUtc));
        OrderReleaseRequest request = await db.ReleaseRequests.AsNoTracking().SingleAsync();
        Assert.Equal((id, OrderReleaseStatus.Pending, 0, Utc("2026-12-10T16:00:00Z")),
            (request.OrderId, request.Status, request.Attempts, request.NextAttemptUtc));
        WarehouseRelease release = JsonSerializer.Deserialize(request.Body, WarehouseJsonContext.Default.WarehouseRelease)!;
        Assert.Equal((request.Id, id, captured.LocationId, captured.OrderedById, captured.TakenOn),
            (release.ReleaseId, release.OrderId, release.DeliveryLocationId, release.OrderedById, release.TakenOn));
        Assert.Equal(captured.Lines.Select(line => (line.Id, line.ProductId, line.ProductCode, line.Quantity, line.Unit)),
            release.Lines.Select(line => (line.LineId, line.ProductId, line.ProductCode, line.Quantity, line.Unit)));
    }

    [Fact] // A2
    public async Task Should_AcceptEachOrderOnce_When_RunsOverlapOrRepeat()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid[] ids = [.. Enumerable.Range(0, 5).Select(_ => Guid.NewGuid())];
        foreach (Guid id in ids) await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        // Four API instances run at once, each in its own context.
        OrderAcceptanceRun[] runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => OrderingTestSupport.AcceptDueAsync(db, clock)));
        OrderAcceptanceRun again = await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal(5, runs.Sum(run => run.Accepted));
        Assert.All(runs, run => Assert.Equal(0, run.Failed));
        Assert.Equal(new OrderAcceptanceRun(0, 0, 0, 0), again);
        Assert.All(await db.Orders.AsNoTracking().ToArrayAsync(), order => Assert.Equal(OrderLifecycleStatus.Accepted, order.Status));
        Assert.Equal(5, await db.OrderLifecycleEvents.CountAsync(step => step.ToStatus == OrderLifecycleStatus.Accepted));
        Assert.Equal(ids.Order(), (await db.ReleaseRequests.AsNoTracking().Select(request => request.OrderId).ToArrayAsync()).Order());
    }

    [Fact] // A3
    public async Task Should_LeaveOnlyTheFailedOrderPending_When_OneDueOrderCannotBeAccepted()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid broken = Guid.NewGuid(), sound = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, broken, clock, acceptance: true);
        await OrderingTestSupport.ReceiveAsync(db, sound, clock, acceptance: true);
        // Its stored body no longer describes the order, so no release can be built for it.
        await db.ReceivedWork.Where(work => work.Id == broken).ExecuteUpdateAsync(set => set.SetProperty(work => work.Body, "{}"));
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        OrderAcceptanceRun run = await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal((1, 1), (run.Accepted, run.Failed));
        ReceivedOrder failed = await db.Orders.AsNoTracking().SingleAsync(order => order.Id == broken);
        Assert.Equal((OrderLifecycleStatus.Pending, (DateTimeOffset?)null), (failed.Status, failed.AcceptedUtc));
        Assert.Equal(1, await db.OrderLifecycleEvents.CountAsync(step => step.OrderId == broken));
        Assert.False(await db.ReleaseRequests.AnyAsync(request => request.OrderId == broken));
        Assert.Equal(OrderLifecycleStatus.Accepted, (await db.Orders.AsNoTracking().SingleAsync(order => order.Id == sound)).Status);
        Assert.True(await db.ReleaseRequests.AnyAsync(request => request.OrderId == sound));
    }

    [Fact] // S6
    public async Task Should_AcceptOverdueOrdersWithBothTimes_When_TheCutOffWasMissed()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid overdue = Guid.NewGuid(), late = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, overdue, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:05:00Z"));
        await OrderingTestSupport.ReceiveAsync(db, late, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:20:00Z")); // restarted after missing 16:00

        await OrderingTestSupport.AcceptDueAsync(db, clock);

        Dictionary<Guid, ReceivedOrder> orders = await db.Orders.AsNoTracking().ToDictionaryAsync(order => order.Id);
        Assert.Equal((OrderLifecycleStatus.Accepted, Utc("2026-12-10T16:00:00Z"), Utc("2026-12-10T16:20:00Z")),
            (orders[overdue].Status, orders[overdue].DueUtc!.Value, orders[overdue].AcceptedUtc!.Value));
        Assert.Equal((OrderLifecycleStatus.Pending, Utc("2026-12-11T13:00:00Z")), (orders[late].Status, orders[late].DueUtc!.Value));
    }

    [Fact] // S7
    public async Task Should_GiveTheBacklogTheNextCutOffWithoutReleasing_When_AcceptanceIsSwitchedOn()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-08T10:00:00Z"));
        Guid tuesday = Guid.NewGuid(), thursday = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, tuesday, clock);
        clock.SetUtcNow(Utc("2026-12-10T11:00:00Z"));
        await OrderingTestSupport.ReceiveAsync(db, thursday, clock);
        clock.SetUtcNow(Utc("2026-12-10T16:20:00Z")); // Operations switch acceptance on after reviewing the backlog

        OrderAcceptanceRun activation = await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal(new OrderAcceptanceRun(2, 0, 0, 0), activation);
        Assert.All(await db.Orders.AsNoTracking().ToArrayAsync(), order =>
            Assert.Equal((OrderLifecycleStatus.Pending, Utc("2026-12-11T13:00:00Z")), (order.Status, order.DueUtc!.Value)));
        Assert.False(await db.ReleaseRequests.AnyAsync());
        clock.SetUtcNow(Utc("2026-12-11T13:00:00Z"));
        Assert.Equal(2, (await OrderingTestSupport.AcceptDueAsync(db, clock)).Accepted);
    }

    [Fact] // WI-067 D4.2
    public async Task Should_AcceptAsStepTwo_When_TheOrderWasReceivedBeforeTheAuditExisted()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        Guid id = Guid.NewGuid();
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(OrderingTestSupport.Order(id), OrderJsonContext.Default.TabletOrder);
        DateTimeOffset received = Utc("2026-12-01T09:00:00Z");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [ReceivedWork] ([Id], [Kind], [RepSubject], [ReceivedUtc], [ContentSha256], [Body], [ResentWithChangesCount])
            VALUES ({id}, 'Order', 'colm', {received}, {new string('a', 64)}, {Encoding.UTF8.GetString(body)}, 0);
            INSERT INTO [Orders] ([Id], [Status], [LocationId], [OrderedById], [CapturingRep], [TakenOn], [SnapshotVersion],
                [SnapshotBuiltUtc], [ReceivedUtc], [DueUtc])
            VALUES ({id}, 'Pending', {Guid.NewGuid()}, {Guid.NewGuid()}, 'colm', {new DateOnly(2026, 12, 1)}, '1.2',
                {OrderingTestSupport.Morning.BuiltUtc}, {received}, {Utc("2026-12-01T16:00:00Z")});
            """);

        await OrderingTestSupport.AcceptDueAsync(db, new FakeTimeProvider(Utc("2026-12-01T16:00:00Z")));

        OrderLifecycleEvent only = await db.OrderLifecycleEvents.AsNoTracking().SingleAsync();
        Assert.Equal((2, OrderLifecycleStatus.Accepted), (only.Sequence, only.ToStatus));
    }

    [Fact] // S6 on restart, then the next cut-off from the one-minute timer
    public async Task Should_CatchUpAtStartAndThenAcceptEachCutOff_When_TheJobIsSwitchedOn()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid overdue = Guid.NewGuid(), friday = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, overdue, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:05:00Z"));
        await OrderingTestSupport.ReceiveAsync(db, friday, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:20:00Z"));
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        await using ServiceProvider services = JobServices(db, catalogue, clock);
        OrderAcceptanceWorker worker = Worker(services, clock, enabled: true);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await AcceptedAsync(db, overdue);
            Assert.Equal(OrderLifecycleStatus.Pending, await StatusAsync(db, friday));
            clock.SetUtcNow(Utc("2026-12-11T12:59:30Z"));
            clock.Advance(OrderAcceptanceWorker.Interval);
            await AcceptedAsync(db, friday);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task Should_AcceptNothing_When_TheJobIsSwitchedOff()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:20:00Z"));
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        await using ServiceProvider services = JobServices(db, catalogue, clock);
        OrderAcceptanceWorker worker = Worker(services, clock, enabled: false);

        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(OrderLifecycleStatus.Pending, await StatusAsync(db, id));
        await worker.StopAsync(CancellationToken.None);
    }

    // The job's own services, as the API registers them, on the test's catalogs and clock.
    private static ServiceProvider JobServices(OrderingDbContext db, CatalogueDbContext catalogue, TimeProvider clock)
    {
        string connection = db.Database.GetConnectionString()!, catalogueConnection = catalogue.Database.GetConnectionString()!;
        ServiceCollection services = new();
        services.AddLogging();
        services.AddDbContext<OrderingDbContext>(options => options.UseSqlServer(connection));
        services.AddDbContext<CatalogueDbContext>(options => options.UseSqlServer(catalogueConnection));
        services.AddSingleton(OrderingTestSupport.Company);
        services.AddSingleton(clock);
        services.AddOptions<OrderAnnotationOptions>();
        services.AddScoped<IOrderAnnotator, NewLocationAnnotator>();
        services.AddScoped<IOrderAnnotator, RepFlaggedAnnotator>();
        services.AddScoped<OrderAnnotations>();
        services.AddScoped<IOrderProductAvailability, CatalogueOrderProductAvailability>();
        services.AddScoped<OrderAcceptanceRecords>();
        services.AddSingleton<ICapturedWorkCheck>(PassingCapturedWorkCheck.Instance);
        services.AddScoped<OrderAcceptance>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static OrderAcceptanceWorker Worker(ServiceProvider services, TimeProvider clock, bool enabled) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), Options.Create(new OrderAcceptanceOptions { Enabled = enabled }), clock,
            NullLogger<OrderAcceptanceWorker>.Instance);

    [Fact] // WI-070 characterisation: an order is due at its cut-off, not a moment before.
    public async Task Should_LeaveTheOrderPendingUntilItsCutOff_When_TheJobRunsJustBefore()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T14:00:00Z"));
        Guid id = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);

        clock.SetUtcNow(Utc("2026-12-10T15:59:59Z"));
        OrderAcceptanceRun early = await OrderingTestSupport.AcceptDueAsync(db, clock);
        OrderLifecycleStatus before = await StatusAsync(db, id);
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        OrderAcceptanceRun due = await OrderingTestSupport.AcceptDueAsync(db, clock);

        Assert.Equal((new OrderAcceptanceRun(0, 0, 0, 0), OrderLifecycleStatus.Pending), (early, before));
        Assert.Equal((new OrderAcceptanceRun(0, 1, 0, 0), OrderLifecycleStatus.Accepted), (due, await StatusAsync(db, id)));
    }

    [Fact] // WI-070 characterisation: a change saved from an order read as Pending fails once another writer has moved it.
    public async Task Should_RefuseAStaleSave_When_AnotherWriterAcceptedTheOrderFirst()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        await using OrderingDbContext stale = OrderingTestSupport.Another(db);
        ReceivedOrder read = await stale.Orders.SingleAsync(order => order.Id == id);

        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        Assert.Equal(1, (await OrderingTestSupport.AcceptDueAsync(db, clock)).Accepted);
        read.Accept(Utc("2026-12-10T16:00:05Z"));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.Equal(1, await db.OrderLifecycleEvents.CountAsync(step => step.ToStatus == OrderLifecycleStatus.Accepted));
        Assert.Equal(1, await db.ReleaseRequests.CountAsync());
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_AvailabilityReadIsCancelled()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid id = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true);
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OrderingTestSupport.AcceptDueAsync(db, clock,
            availability: new FailingAvailability(new OperationCanceledException("Stopped."))));
        Assert.Equal(OrderLifecycleStatus.Pending, await StatusAsync(db, id));
    }

    private static async Task<OrderLifecycleStatus> StatusAsync(OrderingDbContext db, Guid id) =>
        await db.Orders.AsNoTracking().Where(order => order.Id == id).Select(order => order.Status).SingleAsync();

    // The worker runs on its own thread; wait for it rather than for a fixed time.
    private static async Task AcceptedAsync(OrderingDbContext db, Guid id)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        while (await StatusAsync(db, id) != OrderLifecycleStatus.Accepted)
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
    }

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
