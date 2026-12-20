using FieldSales.Calls.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>The Sync screen's reads run on a worker thread and hold the snapshot store's gate, so a read that arrives while a
/// snapshot is being applied waits for it and sees one whole snapshot.</summary>
[Trait("Category", "Integration")]
public sealed class GatedReadTests : IDisposable
{
    private readonly TestTablet tablet = new();
    public void Dispose() => tablet.Dispose();

    private SnapshotStore Store() => new(tablet.Workspace(), tablet.Clock);

    [Fact]
    public async Task Should_WaitAndReadTheNewSnapshot_When_AReadArrivesWhileOneIsBeingApplied()
    {
        await tablet.SyncAsync(Snapshots.Build("colm", locations: 2, products: 5));
        EncodedSnapshot next = EncodedSnapshot.From(Snapshots.Build("colm", locations: 3, products: 5, label: "N"));
        string gzip = Path.Combine(tablet.Root, "next.gz");
        await File.WriteAllBytesAsync(gzip, next.Gzip);
        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ActiveSnapshot> applying = Store().ApplyAsync(gzip, next.Expected, new()
        {
            AtBoundary = boundary =>
            {
                if (boundary != "before-activation") return;
                reached.SetResult();
                release.Task.Wait();
            }
        });
        await reached.Task;

        // The apply holds the gate, stopped just before activation: a read that didn't wait would see the old snapshot.
        var reading = Store().ReadActiveLocationsAsync();
        release.SetResult();

        ActiveSnapshot applied = await applying;
        var (active, locations) = await reading;
        Assert.Equal(applied.Generation, active!.Generation);
        Assert.Equal(3, locations.Count);
    }

    [Fact]
    public async Task Should_ReadTheSameViews_When_ReadAsynchronously()
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 2, products: 2, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(snapshot);
        Assert.True(new CallStore(tablet.Workspace(), tablet.Clock).Save(Guid.NewGuid(), snapshot.Locations[1].Id,
            new(CallChannel.Phone, "Checked the order")).Succeeded);
        UnsentStore unsent = new(tablet.Workspace());

        IReadOnlyList<UnsentView> views = await unsent.ReadViewsAsync();

        Assert.Equal(unsent.ReadViews().Select(view => (view.Item, view.LocationName, view.LocationId, view.CallChannel)),
            views.Select(view => (view.Item, view.LocationName, view.LocationId, view.CallChannel)));
        Assert.Equal(snapshot.Locations[1].Name, Assert.Single(views).LocationName);
    }
}
