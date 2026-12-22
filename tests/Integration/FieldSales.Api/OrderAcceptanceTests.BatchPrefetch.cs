using System.Collections.Concurrent;
using System.Data.Common;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Api.TabletSync;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// Batch-prefetch cut-off reads regression tests: verifies <= N + 4 SQL round-trips within a chunk, constant read-query count as
// due order count scales, single CatalogueDb query per chunk, bounded TOP(limit) queries in NewLocationAnnotator, and multi-chunk
// keyset pagination.
public sealed partial class OrderAcceptanceTests
{
    private sealed class SqlCommandRecorder : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Commands { get; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Commands.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Enqueue(command.CommandText);
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result)
        {
            Commands.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Commands.Enqueue(command.CommandText);
            return new ValueTask<InterceptionResult<int>>(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result)
        {
            Commands.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Commands.Enqueue(command.CommandText);
            return new ValueTask<InterceptionResult<object>>(result);
        }
    }

    private sealed class CountingAvailability(string connectionString, SqlCommandRecorder recorder) : IOrderProductAvailability
    {
        public int Calls { get; private set; }

        public async Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAsync(IReadOnlyCollection<Guid> products,
            CancellationToken ct)
        {
            Calls++;
            await using CatalogueDbContext catalogue = new(new DbContextOptionsBuilder<CatalogueDbContext>()
                .UseSqlServer(connectionString)
                .AddInterceptors(recorder)
                .Options);
            return await new CatalogueOrderProductAvailability(catalogue).ReadAsync(products, ct);
        }
    }

    [Fact]
    public async Task Should_KeepReadQueriesConstantAndWithinNPlus4RoundTrips_When_DueOrderCountScales()
    {
        (int smallTotal, int smallRead, int smallCatalogue, string[] smallOrderingSql) = await RunRecordedBatchAsync(orderCount: 5);
        (int largeTotal, int largeRead, int largeCatalogue, string[] largeOrderingSql) = await RunRecordedBatchAsync(orderCount: 20);

        Assert.True(smallTotal <= 5 + 4, $"Expected <= 9 SQL commands for 5 orders, got {smallTotal}.");
        Assert.True(largeTotal <= 20 + 4, $"Expected <= 24 SQL commands for 20 orders, got {largeTotal}.");
        Assert.Equal(smallRead, largeRead);
        Assert.True(smallRead <= 4, $"Expected <= 4 read/setup SQL commands per chunk, got {smallRead}.");
        Assert.Equal(1, smallCatalogue);
        Assert.Equal(1, largeCatalogue);
        // NewLocationAnnotator batch prefetch must use a bounded TOP(@limit) subquery.
        Assert.Contains(smallOrderingSql, sql => sql.Contains("TOP(", StringComparison.OrdinalIgnoreCase)
            && sql.Contains("Accepted", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(largeOrderingSql, sql => sql.Contains("TOP(", StringComparison.OrdinalIgnoreCase)
            && sql.Contains("Accepted", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Should_UseBoundedTopQuery_When_NewLocationAnnotatorRunsForSingleOrderRelease()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid location = Guid.NewGuid();
        for (int index = 0; index < 4; index++)
        {
            Guid acceptedId = Guid.NewGuid();
            TabletOrder prior = OrderingTestSupport.Order(acceptedId) with { LocationId = location, OrderedById = location };
            await OrderingTestSupport.ReceiveAsync(db, acceptedId, clock, acceptance: true, order: prior);
        }
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));
        Assert.Equal(4, (await OrderingTestSupport.AcceptDueAsync(db, clock)).Accepted);

        clock.SetUtcNow(Utc("2026-12-11T09:00:00Z"));
        Guid heldId = Guid.NewGuid();
        TabletOrder held = OrderingTestSupport.Order(heldId) with { LocationId = location, OrderedById = location };
        await OrderingTestSupport.ReceiveAsync(db, heldId, clock, acceptance: true, order: held);
        await using (OrderingDbContext holdCtx = OrderingTestSupport.Another(db))
            Assert.Equal(OrderDecisionOutcome.Made, await OrderingTestSupport.Decisions(holdCtx, clock).HoldAsync(heldId, "Check", "niamh", default));

        SqlCommandRecorder recorder = new();
        await using OrderingDbContext releaseCtx = new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(db.Database.GetConnectionString()!)
            .AddInterceptors(recorder)
            .Options);
        Assert.Equal(OrderDecisionOutcome.Made, await OrderingTestSupport.Decisions(releaseCtx, clock).ReleaseAsync(heldId, "niamh", default));

        string[] commands = [.. recorder.Commands];
        Assert.Contains(commands, sql => sql.Contains("TOP(", StringComparison.OrdinalIgnoreCase)
            && sql.Contains("Accepted", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await db.OrderAnnotations.AsNoTracking().Where(note => note.OrderId == heldId).ToArrayAsync());
    }

    [Fact]
    public async Task Should_ProcessMultipleChunksWithOneCatalogueQueryPerChunk_When_DueOrdersExceedChunkSize()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));

        int totalOrders = OrderAcceptance.ChunkSize + 5;
        Guid sharedLocation = Guid.NewGuid();
        TabletOrder template = await OrderingTestSupport.OnProductsAsync(catalogue, OrderingTestSupport.Order(Guid.NewGuid(), (5m, "Each")));
        Guid productId = template.Lines[0].ProductId;

        Guid brokenId = Guid.NewGuid();
        for (int index = 0; index < totalOrders; index++)
        {
            Guid id = index == 0 ? brokenId : Guid.NewGuid();
            Guid location = index is 1 or 2 or 3 or 4 ? sharedLocation : Guid.NewGuid();
            TabletOrder order = OrderingTestSupport.Order(id, (5m, "Each")) with
            {
                LocationId = location,
                OrderedById = location,
                Lines = [template.Lines[0] with { Id = Guid.NewGuid(), ProductId = productId }]
            };
            await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true, order: order);
        }
        await db.ReceivedWork.Where(work => work.Id == brokenId).ExecuteUpdateAsync(set => set.SetProperty(work => work.Body, "{}"));
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        SqlCommandRecorder orderingRecorder = new();
        SqlCommandRecorder catalogueRecorder = new();
        CountingAvailability availability = new(catalogue.Database.GetConnectionString()!, catalogueRecorder);
        await using OrderingDbContext own = new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(db.Database.GetConnectionString()!)
            .AddInterceptors(orderingRecorder)
            .Options);

        OrderAcceptanceRun run = await new OrderAcceptance(own, OrderingTestSupport.Company,
            OrderingTestSupport.Records(own, availability), PassingCapturedWorkCheck.Instance, clock,
            NullLogger<OrderAcceptance>.Instance).RunAsync(CancellationToken.None);

        Assert.Equal(new OrderAcceptanceRun(0, totalOrders - 1, 0, 1), run);
        Assert.Equal(2, availability.Calls);
        Assert.Equal(2, catalogueRecorder.Commands.Count);
        string[] sharedNotes = await db.OrderAnnotations.AsNoTracking()
            .Where(note => db.Orders.Any(order => order.Id == note.OrderId && order.LocationId == sharedLocation))
            .Select(note => note.Text)
            .OrderBy(text => text)
            .ToArrayAsync();
        Assert.Equal(["New location — 1st order", "New location — 2nd order", "New location — 3rd order"], sharedNotes);
    }

    [Fact]
    public async Task Should_InvokeOnAcceptedOnlyForCommittedAcceptedOrders_When_ChunkHasHeldAndAlreadyAcceptedOrders()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));
        Guid acceptedId = Guid.NewGuid(), heldId = Guid.NewGuid(), racedId = Guid.NewGuid();
        await OrderingTestSupport.ReceiveAsync(db, acceptedId, clock, acceptance: true);
        await OrderingTestSupport.ReceiveAsync(db, heldId, clock, acceptance: true);
        await OrderingTestSupport.ReceiveAsync(db, racedId, clock, acceptance: true);
        await db.Orders.Where(order => order.Id == heldId)
            .ExecuteUpdateAsync(set => set.SetProperty(order => order.ReceiveCheckedUtc, (DateTimeOffset?)null));
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        RecordingBatchAnnotator recorder = new(onAnnotating: async orderId =>
        {
            if (orderId != racedId) return;
            await using OrderingDbContext rival = OrderingTestSupport.Another(db);
            ReceivedOrder rivalOrder = await rival.Orders.SingleAsync(order => order.Id == racedId);
            rivalOrder.Accept(clock.GetUtcNow());
            await rival.SaveChangesAsync();
        });

        await using OrderingDbContext own = OrderingTestSupport.Another(db);
        OrderAnnotations annotations = new([recorder], NullLogger<OrderAnnotations>.Instance);
        OrderAcceptanceRecords records = new(own, new EmptyAvailability(), annotations, NullLogger<OrderAcceptanceRecords>.Instance);
        OrderAcceptance acceptance = new(own, OrderingTestSupport.Company, records,
            new ScriptedCheck(CapturedWorkVerdict.Held("Held at cut-off.")), clock, NullLogger<OrderAcceptance>.Instance);

        OrderAcceptanceRun run = await acceptance.RunAsync(CancellationToken.None);

        Assert.Equal(new OrderAcceptanceRun(0, 1, 1, 0, Held: 1), run);
        Assert.Equal([acceptedId], recorder.AcceptedOrderIds);
    }

    private sealed class EmptyAvailability : IOrderProductAvailability
    {
        public Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAsync(IReadOnlyCollection<Guid> products,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>>(new Dictionary<Guid, ProductAvailabilityFacts>());
    }

    private sealed class RecordingBatchAnnotator(Func<Guid, Task>? onAnnotating = null) : IBatchOrderAnnotator
    {
        public List<Guid> AcceptedOrderIds { get; } = [];

        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrderNote>>([]);

        public Task<IOrderAnnotationBatch> PrepareBatchAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct) =>
            Task.FromResult<IOrderAnnotationBatch>(new Batch(AcceptedOrderIds, onAnnotating));

        private sealed class Batch(List<Guid> acceptedOrderIds, Func<Guid, Task>? onAnnotating) : IOrderAnnotationBatch
        {
            public async Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct)
            {
                if (onAnnotating is not null) await onAnnotating(order.Order.Id);
                return [];
            }

            public void OnAccepted(OrderAnnotationContext order) => acceptedOrderIds.Add(order.Order.Id);
        }
    }

    private async Task<(int TotalCommands, int ReadCommands, int CatalogueCommands, string[] OrderingCommands)> RunRecordedBatchAsync(int orderCount)
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        await using CatalogueDbContext catalogue = await OrderingTestSupport.CatalogueAsync(sql, Owner);
        FakeTimeProvider clock = new(Utc("2026-12-10T12:00:00Z"));

        TabletOrder seeded = await OrderingTestSupport.OnProductsAsync(catalogue, OrderingTestSupport.Order(Guid.NewGuid(), (6m, "Each"), (12m, "Each")));
        await OrderingTestSupport.SetAvailabilityAsync(catalogue, seeded.Lines[1].ProductId, ProductAvailabilityState.Unavailable);

        Guid repeatLocation = Guid.NewGuid();
        for (int index = 0; index < orderCount; index++)
        {
            Guid id = Guid.NewGuid();
            Guid location = index < 2 ? repeatLocation : Guid.NewGuid();
            TabletOrder order = OrderingTestSupport.Order(id, (6m, "Each"), (12m, "Each")) with
            {
                LocationId = location,
                OrderedById = location,
                Lines = [.. seeded.Lines.Select(line => line with { Id = Guid.NewGuid() })]
            };
            await OrderingTestSupport.ReceiveAsync(db, id, clock, acceptance: true, order: order);
        }
        clock.SetUtcNow(Utc("2026-12-10T16:00:00Z"));

        SqlCommandRecorder orderingRecorder = new();
        SqlCommandRecorder catalogueRecorder = new();
        CountingAvailability availability = new(catalogue.Database.GetConnectionString()!, catalogueRecorder);
        await using OrderingDbContext own = new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(db.Database.GetConnectionString()!)
            .AddInterceptors(orderingRecorder)
            .Options);

        OrderAcceptanceRun run = await new OrderAcceptance(own, OrderingTestSupport.Company,
            OrderingTestSupport.Records(own, availability), PassingCapturedWorkCheck.Instance, clock,
            NullLogger<OrderAcceptance>.Instance).RunAsync(CancellationToken.None);

        Assert.Equal(new OrderAcceptanceRun(0, orderCount, 0, 0), run);
        Assert.Equal(1, availability.Calls);

        string[] orderingCommands = [.. orderingRecorder.Commands];
        int catalogueCommands = catalogueRecorder.Commands.Count;
        int totalCommands = orderingCommands.Length + catalogueCommands;
        // Subtract the N per-order SaveChangesAsync commands to isolate read/setup round-trips.
        int readCommands = totalCommands - orderCount;
        return (totalCommands, readCommands, catalogueCommands, orderingCommands);
    }
}
