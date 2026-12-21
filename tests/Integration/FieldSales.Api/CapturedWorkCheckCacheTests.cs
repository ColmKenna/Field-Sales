using System.Net;
using System.Text;
using System.Text.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Api.TabletSync;
using FieldSales.Calls.Contracts;
using FieldSales.Directory.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "TabletSync")]
public sealed class CapturedWorkCheckCacheTests(TabletSnapshotFixture fixture) : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        await _app.ResetAsync();
        _app.JudgeCapturedWork = true;
        _initialized = true;
    }

    public Task DisposeAsync() => _initialized ? _app.ResetAsync() : Task.CompletedTask;

    [Fact]
    public async Task Should_ReadServedSnapshotFromSqlServerOnceAndBuildPricingLazily_When_UploadingBurstOfCallsAndOrders()
    {
        Geography places = await _app.SeedGeographyAsync();
        Guid hickeys = await _app.CustomerAsync("Hickey's Arklow", places.Arklow.Id);
        await _app.AssignAsync("colm", TerritoryLevel.Town, places.Arklow.Id);
        Category suncare = await _app.CategoryAsync("Suncare");
        Guid sunLotion = await _app.ProductAsync("SUN-030", "SPF30 Sun Lotion 200ml", suncare.Id, price: 12.50m);
        TabletSnapshot morning = await _app.SyncAsync("colm");

        List<string> sqlCommands = [];
        ServedSnapshotCache cache = _app.Api.Services.GetRequiredService<ServedSnapshotCache>();
        IOptions<TabletSnapshotOptions> options = _app.Api.Services.GetRequiredService<IOptions<TabletSnapshotOptions>>();
        string connectionString;
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
            connectionString = scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Database.GetConnectionString()!;

        // 5 calls first: ServedSnapshots queried once, pricing remains uninitialized.
        for (int i = 0; i < 5; i++)
        {
            await using OrderingDbContext db = new(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(connectionString)
                .LogTo(sqlCommands.Add, [RelationalEventId.CommandExecuted]).Options);
            await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
            CapturedWorkCheck check = new(new ServedSnapshots(db, options, _app.Clock), cache,
                scope.ServiceProvider.GetRequiredService<TabletSnapshotBuilder>());

            CapturedWorkVerdict verdict = await check.CheckCallAsync("colm", Call(morning, hickeys), CancellationToken.None);
            Assert.Equal(CapturedWorkOutcome.Passed, verdict.Outcome);
        }

        Assert.Equal(1, sqlCommands.Count(sql => sql.Contains("[ServedSnapshots]", StringComparison.Ordinal)));
        Assert.True(cache.TryGet("colm", morning.Manifest.BuiltUtc, out SnapshotView? cached));
        Assert.False(cached!.IsPricingInitialized);

        // 5 orders next: served from the same cached SnapshotView with zero additional ServedSnapshots SQL queries.
        for (int i = 0; i < 5; i++)
        {
            await using OrderingDbContext db = new(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(connectionString)
                .LogTo(sqlCommands.Add, [RelationalEventId.CommandExecuted]).Options);
            await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
            CapturedWorkCheck check = new(new ServedSnapshots(db, options, _app.Clock), cache,
                scope.ServiceProvider.GetRequiredService<TabletSnapshotBuilder>());

            CapturedWorkVerdict verdict = await check.CheckOrderAsync("colm", Order(morning, hickeys, sunLotion, 12.50m), CancellationToken.None);
            Assert.Equal(CapturedWorkOutcome.Passed, verdict.Outcome);
        }

        Assert.Equal(1, sqlCommands.Count(sql => sql.Contains("[ServedSnapshots]", StringComparison.Ordinal)));
        Assert.True(cached.IsPricingInitialized);
    }

    [Fact]
    public async Task Should_NotCacheForgedSnapshot_When_UploadedOverHttp()
    {
        Geography places = await _app.SeedGeographyAsync();
        Guid hickeys = await _app.CustomerAsync("Hickey's Arklow", places.Arklow.Id);
        Guid murphys = await _app.CustomerAsync("Murphy's Gorey", places.Gorey.Id);
        await _app.AssignAsync("colm", TerritoryLevel.Town, places.Arklow.Id);
        await _app.AssignAsync("aoife", TerritoryLevel.Town, places.Gorey.Id);
        Category suncare = await _app.CategoryAsync("Suncare");
        Guid sunLotion = await _app.ProductAsync("SUN-030", "SPF30 Sun Lotion 200ml", suncare.Id, price: 12.50m);
        TabletSnapshot morning = await _app.SyncAsync("colm");

        DateTimeOffset forgedUtc = new(2026, 9, 20, 0, 0, 0, TimeSpan.Zero);
        TabletSnapshot forged = morning with { Manifest = morning.Manifest with { BuiltUtc = forgedUtc } };
        TabletOrder order = Order(forged, murphys, sunLotion, 12.50m);
        TabletCall validCall = Call(morning, hickeys);

        using HttpClient client = _app.ClientAs("colm", [BusinessRoles.FieldSalesperson]);
        using HttpResponseMessage forgedResponse = await client.PutAsync(TabletUploadContract.OrderPath(order.Id),
            new StringContent(JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder), Encoding.UTF8, TabletUploadContract.MediaType));
        using HttpResponseMessage validResponse = await client.PutAsync(TabletUploadContract.CallPath(validCall.Id),
            new StringContent(JsonSerializer.Serialize(validCall, CallJsonContext.Default.TabletCall), Encoding.UTF8, TabletUploadContract.MediaType));

        Assert.Equal(HttpStatusCode.BadRequest, forgedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, validResponse.StatusCode);

        ServedSnapshotCache cache = _app.Api.Services.GetRequiredService<ServedSnapshotCache>();
        Assert.False(cache.TryGet("colm", forgedUtc, out _));
        Assert.True(cache.TryGet("colm", morning.Manifest.BuiltUtc, out SnapshotView? view));
        Assert.False(view!.IsPricingInitialized);
    }

    private static TabletOrder Order(TabletSnapshot snapshot, Guid locationId, Guid productId, decimal price)
    {
        OrderSnapshotRef source = new(snapshot.Manifest.Version, snapshot.Manifest.BuiltUtc);
        OrderLine line = new(Guid.NewGuid(), productId, "SUN-030", "SPF30 Sun Lotion 200ml", 6m, "Each",
            new OrderLinePrice(price, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, price, true)]),
            source);
        return new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.ReadyToSend,
            locationId, locationId, "colm", new DateOnly(2026, 10, 1), null, source, [line]);
    }

    private static TabletCall Call(TabletSnapshot snapshot, Guid locationId) =>
        new(CallContract.Schema, CallContract.CurrentVersion, Guid.NewGuid(), locationId, "colm", new DateOnly(2026, 10, 1),
            new DateTimeOffset(2026, 10, 1, 9, 15, 0, TimeSpan.FromHours(1)), CallChannel.InPerson,
            new(snapshot.Manifest.Version, snapshot.Manifest.BuiltUtc), "Presented the autumn range");
}
