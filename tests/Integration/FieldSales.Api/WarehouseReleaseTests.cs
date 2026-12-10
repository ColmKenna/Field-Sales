using System.Net;
using System.Text;
using FieldSales.Api.Ordering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 6: each accepted order's release reaches the warehouse once, a failure is retried or put in
// front of Operations, and nothing is lost silently. The warehouse is a stub that de-duplicates by release id, as the real
// one confirmed it does (MI-04).
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class WarehouseReleaseTests(SqlServerFixture sql)
{
    private const string Owner = "WarehouseRelease";
    private static readonly DateTimeOffset CutOff = new(2026, 12, 10, 16, 0, 0, TimeSpan.Zero);

    [Fact] // R1
    public async Task Should_RecordTheConfirmationAndSendNothingMore_When_TheWarehouseConfirmsTheRelease()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(CutOff);
        OrderReleaseRequest release = await AcceptedReleaseAsync(db, clock);
        StubWarehouse warehouse = new();

        WarehouseReleaseRun first = await SendAsync(db, warehouse, clock);
        clock.Advance(TimeSpan.FromHours(2));
        WarehouseReleaseRun later = await SendAsync(db, warehouse, clock);

        Assert.Equal((new WarehouseReleaseRun(1, 0, 0), new WarehouseReleaseRun(0, 0, 0)), (first, later));
        Assert.Single(warehouse.Requests);
        OrderReleaseRequest confirmed = await db.ReleaseRequests.AsNoTracking().SingleAsync();
        Assert.Equal((OrderReleaseStatus.Confirmed, CutOff, "WH-1", 1, (string?)null),
            (confirmed.Status, confirmed.ConfirmedUtc!.Value, confirmed.WarehouseReference, confirmed.Attempts, confirmed.LastFailure));
        OrderReleaseLogEntry entry = await db.ReleaseLog.AsNoTracking().SingleAsync();
        Assert.Equal((release.Id, OrderReleaseLogKind.Confirmed, "WH-1"), (entry.ReleaseId, entry.Kind, entry.Detail));
        Assert.Equal(OrderLifecycleStatus.Accepted, (await db.Orders.AsNoTracking().SingleAsync()).Status);
    }

    [Fact] // R2
    public async Task Should_RecoverTheOriginalConfirmation_When_TheAcknowledgementIsLostAndTheServiceRestarts()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(CutOff);
        OrderReleaseRequest release = await AcceptedReleaseAsync(db, clock);
        StubWarehouse warehouse = new() { LoseNextAcknowledgement = true };

        WarehouseReleaseRun lost = await SendAsync(db, warehouse, clock);
        clock.Advance(TimeSpan.FromMinutes(1)); // a new sender, as after a restart
        WarehouseReleaseRun recovered = await SendAsync(db, warehouse, clock);

        Assert.Equal((new WarehouseReleaseRun(0, 1, 0), new WarehouseReleaseRun(1, 0, 0)), (lost, recovered));
        Assert.Equal(2, warehouse.Requests.Count);
        Assert.All(warehouse.Requests, request => Assert.Equal((release.Id.ToString(), release.Body), (request.IdempotencyKey, request.Body)));
        Assert.Equal("WH-1", Assert.Single(warehouse.Orders).Value);
        Assert.Equal("WH-1", (await db.ReleaseRequests.AsNoTracking().SingleAsync()).WarehouseReference);
    }

    [Fact] // R3, transient
    public async Task Should_RetryAfterOneFiveAndFifteenMinutesThenHourly_When_TheWarehouseKeepsFailing()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(CutOff);
        await AcceptedReleaseAsync(db, clock);
        StubWarehouse warehouse = new() { Answer = HttpStatusCode.ServiceUnavailable };
        List<TimeSpan> waits = [];

        for (int attempt = 0; attempt < 5; attempt++)
        {
            DateTimeOffset attempted = clock.GetUtcNow();
            Assert.Equal(1, (await SendAsync(db, warehouse, clock)).Retrying);
            OrderReleaseRequest waiting = await db.ReleaseRequests.AsNoTracking().SingleAsync();
            waits.Add(waiting.NextAttemptUtc - attempted);
            clock.SetUtcNow(waiting.NextAttemptUtc - TimeSpan.FromSeconds(1));
            Assert.Equal(new WarehouseReleaseRun(0, 0, 0), await SendAsync(db, warehouse, clock)); // not due yet
            clock.SetUtcNow(waiting.NextAttemptUtc);
        }

        Assert.Equal([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(1)], waits);
        OrderReleaseRequest still = await db.ReleaseRequests.AsNoTracking().SingleAsync();
        Assert.Equal((OrderReleaseStatus.Pending, 5), (still.Status, still.Attempts));
        Assert.Contains("503", still.LastFailure);
        Assert.Equal(5, await db.ReleaseLog.CountAsync(entry => entry.Kind == OrderReleaseLogKind.Failed));
        Assert.Single(warehouse.Requests.Select(request => request.Body).Distinct());
    }

    [Fact] // R3, permanent
    public async Task Should_WaitForOperationsAndSendTheSameReleaseAgain_When_TheWarehouseRefusesIt()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(CutOff);
        OrderReleaseRequest release = await AcceptedReleaseAsync(db, clock);
        StubWarehouse warehouse = new() { Answer = HttpStatusCode.UnprocessableEntity };

        Assert.Equal(1, (await SendAsync(db, warehouse, clock)).Rejected);
        clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(new WarehouseReleaseRun(0, 0, 0), await SendAsync(db, warehouse, clock)); // never retried on its own
        OrderReleaseRequest refused = await db.ReleaseRequests.SingleAsync();
        Assert.Equal((OrderReleaseStatus.Rejected, CutOff), (refused.Status, refused.RejectedUtc!.Value));
        Assert.Contains("Unknown product", refused.LastFailure);

        warehouse.Answer = HttpStatusCode.Created; // Operations corrected the product mapping
        db.ReleaseLog.Add(refused.Replay(clock.GetUtcNow(), "niamh"));
        await db.SaveChangesAsync();
        Assert.Equal(1, (await SendAsync(db, warehouse, clock)).Confirmed);

        Assert.Equal(2, warehouse.Requests.Count);
        Assert.All(warehouse.Requests, request => Assert.Equal((release.Id.ToString(), release.Body), (request.IdempotencyKey, request.Body)));
        Assert.Equal([OrderReleaseLogKind.Rejected, OrderReleaseLogKind.Replayed, OrderReleaseLogKind.Confirmed],
            await db.ReleaseLog.AsNoTracking().OrderBy(entry => entry.Id).Select(entry => entry.Kind).ToArrayAsync());
        Assert.Equal("niamh", (await db.ReleaseLog.AsNoTracking().SingleAsync(entry => entry.Kind == OrderReleaseLogKind.Replayed)).Actor);
    }

    [Fact]
    public async Task Should_SendEachReleaseOnce_When_SendersOverlap()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(CutOff);
        await AcceptedReleaseAsync(db, clock);
        TaskCompletionSource firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubWarehouse warehouse = new()
        {
            OnBeforeReplyAsync = async ct =>
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
        };

        Task<WarehouseReleaseRun> first = SendAsync(db, warehouse, clock);
        Task<WarehouseReleaseRun>[] others = [];
        try
        {
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            others = [.. Enumerable.Range(0, 3).Select(_ => SendAsync(db, warehouse, clock))];
        }
        finally
        {
            releaseFirst.TrySetResult();
        }
        WarehouseReleaseRun[] runs = await Task.WhenAll([first, .. others]);

        Assert.Equal(1, runs.Sum(run => run.Confirmed));
        Assert.Single(warehouse.Requests);
    }

    [Fact]
    public async Task Should_RefuseUpdatesAndDeletes_When_AnythingTriesToChangeTheReleaseLog()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(CutOff);
        await AcceptedReleaseAsync(db, clock);
        await SendAsync(db, new StubWarehouse(), clock);

        var update = await Assert.ThrowsAsync<SqlException>(() =>
            db.ReleaseLog.ExecuteUpdateAsync(set => set.SetProperty(entry => entry.Detail, "Changed")));
        var delete = await Assert.ThrowsAsync<SqlException>(() => db.ReleaseLog.ExecuteDeleteAsync());

        Assert.Equal((51068, 51068), (update.Number, delete.Number));
        Assert.Equal("WH-1", (await db.ReleaseLog.AsNoTracking().SingleAsync()).Detail);
    }

    [Fact]
    public async Task Should_KeepLaterClaimsLive_When_AReleaseBatchOutlastsOneLease()
    {
        await using OrderingDbContext db = await OrderingTestSupport.MigratedAsync(sql, Owner);
        FakeTimeProvider clock = new(CutOff);
        FakeTimeProvider received = new(CutOff.AddHours(-4));
        for (int i = 0; i < 2; i++)
            await OrderingTestSupport.ReceiveAsync(db, Guid.NewGuid(), received, acceptance: true);
        Assert.Equal(2, (await OrderingTestSupport.AcceptDueAsync(db, clock)).Accepted);

        int attempts = 0;
        WarehouseReleaseRun? overlapping = null;
        StubWarehouse warehouse = new()
        {
            OnBeforeReplyAsync = async _ =>
            {
                if (++attempts == 1) clock.Advance(WarehouseReleaseSender.ClaimLease + TimeSpan.FromSeconds(1));
                else overlapping = await SendAsync(db, new StubWarehouse(), clock);
            }
        };
        WarehouseReleaseRun run = await SendAsync(db, warehouse, clock);
        Assert.Equal(new WarehouseReleaseRun(0, 0, 0), overlapping);
        Assert.Equal(2, run.Confirmed);
    }

    // One order received on Thursday and accepted at its 16:00 cut-off, with its release waiting to be sent.
    private static async Task<OrderReleaseRequest> AcceptedReleaseAsync(OrderingDbContext db, FakeTimeProvider clock)
    {
        FakeTimeProvider received = new(CutOff.AddHours(-4));
        await OrderingTestSupport.ReceiveAsync(db, Guid.NewGuid(), received, acceptance: true);
        Assert.Equal(1, (await OrderingTestSupport.AcceptDueAsync(db, clock)).Accepted);
        return await db.ReleaseRequests.AsNoTracking().SingleAsync();
    }

    // One sending run in its own context, as a freshly started sender would have.
    private static async Task<WarehouseReleaseRun> SendAsync(OrderingDbContext db, StubWarehouse warehouse, TimeProvider clock)
    {
        await using OrderingDbContext own = OrderingTestSupport.Another(db);
        WarehouseReleaseClient client = new(new HttpClient(warehouse, disposeHandler: false) { BaseAddress = new Uri("https://warehouse.test/api/") },
            Options.Create(new WarehouseReleaseOptions { Enabled = true, BaseAddress = "https://warehouse.test/api/", ApiKey = "test-key" }));
        return await new WarehouseReleaseSender(own, client, clock, NullLogger<WarehouseReleaseSender>.Instance).RunAsync(CancellationToken.None);
    }

    // De-duplicates by release id: a release seen before gets its original reference back, never a second order.
    private sealed class StubWarehouse : HttpMessageHandler
    {
        private readonly Lock _gate = new();
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.Created;
        public bool LoseNextAcknowledgement { get; set; }
        public Func<CancellationToken, Task>? OnBeforeReplyAsync { get; init; }
        public List<(string IdempotencyKey, string Body)> Requests { get; } = [];
        public Dictionary<string, string> Orders { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string key = Assert.Single(request.Headers.GetValues(WarehouseReleaseClient.IdempotencyKeyHeader));
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (OnBeforeReplyAsync is not null) await OnBeforeReplyAsync(cancellationToken);
            lock (_gate)
            {
                Requests.Add((key, body));
                if (Answer == HttpStatusCode.UnprocessableEntity)
                    return Reply(Answer, """{"detail":"Unknown product P-1"}""");
                if (Answer != HttpStatusCode.Created) return Reply(Answer, "");
                if (!Orders.TryGetValue(key, out string? reference)) Orders[key] = reference = $"WH-{Orders.Count + 1}";
                if (LoseNextAcknowledgement)
                {
                    LoseNextAcknowledgement = false;
                    throw new HttpRequestException("The connection closed before the acknowledgement arrived.");
                }
                return Reply(HttpStatusCode.Created, $$"""{"releaseId":"{{key}}","warehouseReference":"{{reference}}"}""");
            }
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
