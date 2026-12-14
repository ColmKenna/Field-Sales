using System.Text;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Directory.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>WI-075 (T-7.5.1, D1): snapshot 1.7 carries the status of the rep's own recent orders at their Locations, the reason only
/// for a rejected one, never a hold note, and what was despatched of each line per day.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "TabletSync")]
public sealed class TabletSentOrderSnapshotTests(TabletSnapshotFixture fixture) : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private static readonly OrderSnapshotRef Morning = new("1.6", new DateTimeOffset(2026, 9, 28, 6, 30, 0, TimeSpan.Zero));
    private static readonly DateOnly TakenOn = new(2026, 9, 28);
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync() { await _app.ResetAsync(); _initialized = true; }
    public async Task DisposeAsync() { if (_initialized) await _app.ResetAsync(); }

    [Fact]
    public async Task Should_IncludeEachOrdersStatusAndLineDespatches_When_TheRepsSnapshotIsBuilt()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder pending = await ReceiveAsync(murphys), held = await ReceiveAsync(murphys), rejected = await ReceiveAsync(murphys);
        TabletOrder accepted = await ReceiveAsync(murphys, 36m, 24m);
        await SetAsync(held.Id, OrderLifecycleStatus.Held, holdNote: "Credit stop — call Mary before releasing");
        await SetAsync(rejected.Id, OrderLifecycleStatus.Rejected, rejectionReason: "Account on hold");
        await SetAsync(accepted.Id, OrderLifecycleStatus.Accepted);
        Guid spf30 = accepted.Lines[0].Id, aftersun = accepted.Lines[1].Id;
        await DespatchAsync(accepted.Id, 0, new DateOnly(2026, 9, 29), (spf30, 12m), (aftersun, 24m));
        await DespatchAsync(accepted.Id, 1, new DateOnly(2026, 9, 30), (spf30, 6m));
        await DespatchAsync(accepted.Id, 2, new DateOnly(2026, 9, 30), (spf30, 6m)); // Twice that day: summed.

        TabletSnapshot snapshot = await _app.SyncAsync("colm");

        Assert.Equal("1.9", snapshot.Manifest.Version);
        Assert.Equal(new SnapshotSentOrder[]
        {
            new(pending.Id, murphys, SnapshotOrderStatuses.Pending, TakenOn: TakenOn), new(held.Id, murphys, SnapshotOrderStatuses.Held, TakenOn: TakenOn),
            new(rejected.Id, murphys, SnapshotOrderStatuses.Rejected, "Account on hold", TakenOn),
            new(accepted.Id, murphys, SnapshotOrderStatuses.Accepted, TakenOn: TakenOn)
        }.OrderBy(order => order.OrderId), snapshot.SentOrders!);
        Assert.Equal(new SnapshotOrderDespatch[]
        {
            new(accepted.Id, spf30, new DateOnly(2026, 9, 29), 12m), new(accepted.Id, spf30, new DateOnly(2026, 9, 30), 12m),
            new(accepted.Id, aftersun, new DateOnly(2026, 9, 29), 24m)
        }.OrderBy(row => row.LineId).ThenBy(row => row.DespatchedOn), snapshot.OrderDespatches!);
        Assert.Equal((4, 3), (snapshot.Manifest.Counts.SentOrders, snapshot.Manifest.Counts.OrderDespatches));
    }

    [Fact] // HO-US-006: the hold note is internal
    public async Task Should_NeverIncludeTheHoldNote_When_AnOrderIsHeld()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder held = await ReceiveAsync(murphys);
        await SetAsync(held.Id, OrderLifecycleStatus.Held, holdNote: "Credit stop — call Mary before releasing");

        TabletSnapshot snapshot = await _app.SyncAsync("colm");

        Assert.Equal(new SnapshotSentOrder(held.Id, murphys, SnapshotOrderStatuses.Held, TakenOn: TakenOn), Assert.Single(snapshot.SentOrders!));
        Assert.DoesNotContain("Mary", JsonSerializer.Serialize(snapshot, SnapshotContract.JsonOptions));
    }

    [Fact] // D1
    public async Task Should_LeaveOutOtherRepsAndOlderOrders_When_StatusesAreBuilt()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder recent = await ReceiveAsync(murphys), old = await ReceiveAsync(murphys), aoifes = await ReceiveAsync(murphys);
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            DateTimeOffset now = _app.Clock.GetUtcNow();
            await db.Orders.Where(order => order.Id == old.Id).ExecuteUpdateAsync(set => set.SetProperty(order => order.ReceivedUtc, now.AddDays(-30).AddMinutes(-1)));
            await db.Orders.Where(order => order.Id == recent.Id).ExecuteUpdateAsync(set => set.SetProperty(order => order.ReceivedUtc, now.AddDays(-30).AddMinutes(1)));
            await db.Orders.Where(order => order.Id == aoifes.Id).ExecuteUpdateAsync(set => set.SetProperty(order => order.CapturingRep, "aoife"));
        }

        TabletSnapshot snapshot = await _app.SyncAsync("colm");

        Assert.Equal([recent.Id], snapshot.SentOrders!.Select(order => order.OrderId));
    }

    private async Task<Guid> MurphysAsync()
    {
        Geography places = await _app.SeedGeographyAsync();
        Guid murphys = await _app.CustomerAsync("Murphy's Pharmacy", places.Arklow.Id);
        await _app.AssignAsync("colm", TerritoryLevel.Town, places.Arklow.Id);
        return murphys;
    }

    // Received through the same receiver the upload endpoint uses, with a line per quantity.
    private async Task<TabletOrder> ReceiveAsync(Guid location, params decimal[] quantities)
    {
        Guid id = Guid.NewGuid();
        OrderLine[] lines = [.. (quantities.Length == 0 ? [2m] : quantities).Select(quantity => new OrderLine(Guid.NewGuid(), Guid.NewGuid(),
            "CODE", "Name", quantity, "Each", new OrderLinePrice(2.50m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 2.50m, true)]), Morning))];
        TabletOrder order = new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, location, location,
            "colm", TakenOn, null, Morning, lines);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        ReceiveResult result = await scope.ServiceProvider.GetRequiredService<TabletWorkReceiver>().ReceiveOrderAsync(id, "colm",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder)), CancellationToken.None);
        Assert.Equal(ReceiveOutcome.Received, result.Outcome);
        return order;
    }

    // Stands in for head office's decisions; the decision rules are covered by OrderDecisionTests.
    private async Task SetAsync(Guid id, OrderLifecycleStatus status, string? holdNote = null, string? rejectionReason = null)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Assert.Equal(1, await db.Orders.Where(order => order.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(order => order.Status, status)
            .SetProperty(order => order.AcceptedUtc, order => status == OrderLifecycleStatus.Accepted ? order.ReceivedUtc : null)
            .SetProperty(order => order.HoldNote, holdNote)
            .SetProperty(order => order.HeldUtc, order => holdNote == null ? null : order.ReceivedUtc)
            .SetProperty(order => order.HeldBy, holdNote == null ? null : "niamh")
            .SetProperty(order => order.RejectionReason, rejectionReason)
            .SetProperty(order => order.RejectedUtc, order => rejectionReason == null ? null : order.ReceivedUtc)
            .SetProperty(order => order.RejectedBy, rejectionReason == null ? null : "niamh")));
    }

    private async Task DespatchAsync(Guid id, int lastNumber, DateOnly on, params (Guid LineId, decimal Quantity)[] lines)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.Despatches.Add(OrderFulfilment.Despatch(id, lastNumber, new DespatchEntry(on, lines), _app.Clock.GetUtcNow(), OrderDespatchSource.HeadOffice, "niamh"));
        await db.SaveChangesAsync();
    }
}
