using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-081 (T-8.5.1): Home's "not supplied" count. C1 pins Home's counters before the count exists.</summary>
public sealed partial class HomeRecordTests
{
    [Fact] // C1
    public async Task Should_ShowOnlyTheUnsentCounter_When_NoLineHasBeenRemoved()
    {
        using TestTablet tablet = new();
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 2, products: 2, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(snapshot);
        Guid shop = snapshot.Locations[0].Id, order = Guid.NewGuid();
        Assert.True(new OrderStore(tablet.Workspace(), tablet.Clock).AddLine(order, shop, snapshot.Products[0].Id, 6m).Succeeded);
        Assert.True(new UnsentStore(tablet.Workspace()).MarkSent(order, tablet.Clock.GetUtcNow()));
        // The day now knows the order as Accepted and partly despatched, with nothing removed from it.
        await tablet.SyncAsync(snapshot with
        {
            SentOrders = [new(order, shop, SnapshotOrderStatuses.Accepted)],
            OrderDespatches = [new(order, OrderLineId(tablet, order), new DateOnly(2026, 9, 30), 2m)],
            Manifest = snapshot.Manifest with
            {
                BuiltUtc = tablet.Clock.GetUtcNow(), Counts = snapshot.Manifest.Counts with { SentOrders = 1, OrderDespatches = 1 }
            }
        });

        HomeDayRecord record = new HomeRecordReader(tablet.Workspace(), tablet.Clock).Read();

        Assert.Equal(new HomeCounter("unsent", "Unsent", 0, "/sync"), Assert.Single(record.Counters));
    }

    private static Guid OrderLineId(TestTablet tablet, Guid order) =>
        OrderStore.Parse(new UnsentStore(tablet.Workspace()).FindSent(order)!.Item)!.Lines[0].Id;
}
