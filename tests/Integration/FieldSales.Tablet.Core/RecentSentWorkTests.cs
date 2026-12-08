using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-075 D2: T-05's Recent list — this shop's sent calls and orders from this tablet, newest five, each order with its
/// last known status from the downloaded day.</summary>
[Trait("Category", "Integration")]
public sealed class RecentSentWorkTests : IDisposable
{
    private readonly TestTablet tablet = new();
    private TabletSnapshot snapshot = null!;

    public void Dispose() => tablet.Dispose();

    private Guid Shop => snapshot.Locations[0].Id;

    private TabletOrder SentOrder(Guid shop, int lines)
    {
        OrderStore orders = new(tablet.Workspace(), tablet.Clock);
        Guid id = Guid.NewGuid();
        OrderResult result = new(null, null);
        for (int line = 0; line < lines; line++) result = orders.AddLine(id, shop, snapshot.Products[line].Id, 36m);
        Assert.True(result.Succeeded, result.Error);
        Assert.True(new UnsentStore(tablet.Workspace()).MarkSent(id, tablet.Clock.GetUtcNow()));
        tablet.Clock.Advance(TimeSpan.FromMinutes(5));
        return result.Order!;
    }

    private Guid SentCall()
    {
        Guid id = Guid.NewGuid();
        Assert.True(new CallStore(tablet.Workspace(), tablet.Clock).Save(id, Shop, new(CallChannel.InPerson, "Pitched the autumn range")).Succeeded);
        Assert.True(new UnsentStore(tablet.Workspace()).MarkSent(id, tablet.Clock.GetUtcNow()));
        tablet.Clock.Advance(TimeSpan.FromMinutes(5));
        return id;
    }

    private IReadOnlyList<RecentItem> Recent() => RecentSentWork.Read(tablet.Workspace(), Shop, tablet.Clock);

    [Fact]
    public async Task Should_ListSentOrdersWithTheirStatusAndSentCalls_NewestFirst()
    {
        snapshot = Snapshots.Build("colm", locations: 2, products: 3, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(snapshot);
        TabletOrder accepted = SentOrder(Shop, 2);
        Guid call = SentCall();
        TabletOrder unknown = SentOrder(Shop, 1);
        SentOrder(snapshot.Locations[1].Id, 1); // Another shop's order isn't listed.
        Assert.True(new OrderStore(tablet.Workspace(), tablet.Clock).AddLine(Guid.NewGuid(), Shop, snapshot.Products[0].Id, 1m).Succeeded); // Unsent.
        SnapshotSentOrder[] sent = [new(accepted.Id, Shop, SnapshotOrderStatuses.Accepted)];
        SnapshotOrderDespatch[] despatched = [new(accepted.Id, accepted.Lines[0].Id, new DateOnly(2026, 9, 30), 12m)];
        await tablet.SyncAsync(snapshot with
        {
            SentOrders = sent, OrderDespatches = despatched,
            Manifest = snapshot.Manifest with { BuiltUtc = tablet.Clock.GetUtcNow(), Counts = snapshot.Manifest.Counts with { SentOrders = 1, OrderDespatches = 1 } }
        });

        IReadOnlyList<RecentItem> recent = Recent();

        Assert.Equal([
            (UnsentKind.Order, unknown.Id, "Order · 1 line · Sent"),
            (UnsentKind.Call, call, "Call 1 Oct · In person · Pitch notes"),
            (UnsentKind.Order, accepted.Id, "Order · 2 lines · Accepted, partly sent")
        ], recent.Select(item => (item.Kind, item.Id, item.Text)));
    }

    [Fact]
    public async Task Should_ShowOnlyTheNewestFive_When_MoreWereSent()
    {
        snapshot = Snapshots.Build("colm", locations: 1, products: 1, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(snapshot);
        Guid[] calls = [.. Enumerable.Range(0, 6).Select(_ => SentCall())];

        Assert.Equal(calls.Reverse().Take(RecentSentWork.Shown), Recent().Select(item => item.Id));
    }

    [Fact]
    public void Should_ListNothing_When_NothingWasEverSaved()
    {
        snapshot = Snapshots.Build("colm", locations: 1, products: 1, version: SnapshotContract.CurrentVersion);

        Assert.Empty(Recent());
    }
}
