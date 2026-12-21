using System.Diagnostics;
using System.Text.Json;
using FieldSales.Calls.Contracts;
using FieldSales.Catalogue.Contracts;
using FieldSales.Snapshot.Contracts;
using Xunit.Abstractions;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>The Sync screen's reads run on a worker thread and hold the snapshot store's gate, so a read that arrives while a
/// snapshot is being applied waits for it and sees one whole snapshot.</summary>
[Trait("Category", "Integration")]
public sealed class GatedReadTests(ITestOutputHelper output) : IDisposable
{
    private readonly TestTablet tablet = new();
    public void Dispose() => tablet.Dispose();

    private SnapshotStore Store() => new(tablet.Workspace(), tablet.Clock);

    private void SaveUnsent(Guid id, string json, UnsentKind kind = UnsentKind.Call) =>
        new UnsentStore(tablet.Workspace()).Save(new(id, kind, tablet.Clock.GetUtcNow(), json));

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

    [Fact]
    public async Task Should_ResolveAssignedRetainedAndFallbackShopNames_When_ReadingUnsentViews()
    {
        TabletSnapshot initial = Snapshots.Build("colm", locations: 2, products: 2, version: SnapshotContract.CurrentVersion);
        SnapshotLocation assignedShop = initial.Locations[0];
        SnapshotLocation unassignedRetainedShop = initial.Locations[1];
        await tablet.SyncAsync(initial);

        Guid assignedItemId = Guid.NewGuid();
        Guid retainedItemId = Guid.NewGuid();
        Guid missingRetentionItemId = Guid.NewGuid();
        Guid emptyGuidItemId = Guid.NewGuid();
        Guid missingLocationIdItemId = Guid.NewGuid();
        Guid unretainedShopId = Guid.NewGuid();

        CallStore calls = new(tablet.Workspace(), tablet.Clock);
        Assert.True(calls.Save(assignedItemId, assignedShop.Id, new(CallChannel.InPerson, "Assigned visit")).Succeeded);
        Assert.True(calls.Save(retainedItemId, unassignedRetainedShop.Id, new(CallChannel.Phone, "Soon unassigned")).Succeeded);

        // Next sync drops unassignedRetainedShop from active locations while keeping assignedShop active.
        TabletSnapshot next = initial with
        {
            Manifest = initial.Manifest with { Counts = initial.Manifest.Counts with { Locations = 1 } },
            Locations = [assignedShop]
        };
        await tablet.SyncAsync(next);

        SaveUnsent(missingRetentionItemId, JsonSerializer.Serialize(new { locationId = unretainedShopId, channel = nameof(CallChannel.Phone) }));
        SaveUnsent(emptyGuidItemId, JsonSerializer.Serialize(new { locationId = Guid.Empty, channel = nameof(CallChannel.Phone) }));
        SaveUnsent(missingLocationIdItemId, JsonSerializer.Serialize(new { channel = nameof(CallChannel.InPerson) }));

        UnsentStore unsent = new(tablet.Workspace());
        IReadOnlyList<UnsentView> asyncViews = await unsent.ReadViewsAsync();
        IReadOnlyList<UnsentView> syncViews = unsent.ReadViews();

        foreach (IReadOnlyList<UnsentView> views in new[] { asyncViews, syncViews })
        {
            Dictionary<Guid, UnsentView> byId = views.ToDictionary(view => view.Item.Id);
            Assert.Equal(5, byId.Count);
            Assert.Equal(assignedShop.Name, byId[assignedItemId].LocationName);
            Assert.Equal(unassignedRetainedShop.Name, byId[retainedItemId].LocationName);
            Assert.Equal("Shop details unavailable", byId[missingRetentionItemId].LocationName);
            Assert.Equal("Shop details unavailable", byId[emptyGuidItemId].LocationName);
            Assert.Equal(Guid.Empty, byId[emptyGuidItemId].LocationId);
            Assert.Equal("Shop details unavailable", byId[missingLocationIdItemId].LocationName);
            Assert.Null(byId[missingLocationIdItemId].LocationId);
        }
    }

    [Fact]
    public async Task Should_FallbackWithoutReadingRetention_When_SnapshotDatabaseIsAbsent()
    {
        RepWorkspace workspace = tablet.Workspace();
        Guid shopId = Guid.NewGuid();
        Guid itemId = Guid.NewGuid();
        SaveUnsent(itemId, JsonSerializer.Serialize(new { locationId = shopId, channel = nameof(CallChannel.Phone) }));
        // Corrupt retained-locations.json to prove it is never read when snapshot.db is absent.
        await File.WriteAllTextAsync(workspace.RetainedLocationsPath, "{not-json");

        UnsentStore unsent = new(workspace);
        UnsentView asyncView = Assert.Single(await unsent.ReadViewsAsync());
        UnsentView syncView = Assert.Single(unsent.ReadViews());

        Assert.Equal("Shop details unavailable", asyncView.LocationName);
        Assert.Equal(shopId, asyncView.LocationId);
        Assert.Equal("Shop details unavailable", syncView.LocationName);
    }

    [Fact]
    public async Task Should_PreferAssignedNameOverRetainedName_And_ThrowOnCorruptedRetentionForUnassignedLookup()
    {
        TabletSnapshot initial = Snapshots.Build("colm", locations: 2, products: 1, version: SnapshotContract.CurrentVersion);
        SnapshotLocation shop = initial.Locations[0] with { Name = "Old Retained Name" };
        SnapshotLocation dropped = initial.Locations[1] with { Name = "Dropped Shop" };
        await tablet.SyncAsync(initial with { Locations = [shop, dropped] });

        Guid assignedItemId = Guid.NewGuid();
        Guid droppedItemId = Guid.NewGuid();
        CallStore calls = new(tablet.Workspace(), tablet.Clock);
        Assert.True(calls.Save(assignedItemId, shop.Id, new(CallChannel.InPerson, "Before rename")).Succeeded);
        Assert.True(calls.Save(droppedItemId, dropped.Id, new(CallChannel.Phone, "Will be dropped")).Succeeded);

        // Rename the assigned shop and drop the second shop; retained-locations.json still holds "Old Retained Name" for shop.Id.
        SnapshotLocation renamed = shop with { Name = "Current Assigned Name" };
        TabletSnapshot next = initial with
        {
            Manifest = initial.Manifest with { Counts = initial.Manifest.Counts with { Locations = 1 } },
            Locations = [renamed]
        };
        await tablet.SyncAsync(next);

        UnsentStore unsent = new(tablet.Workspace());
        Dictionary<Guid, UnsentView> views = (await unsent.ReadViewsAsync()).ToDictionary(view => view.Item.Id);
        Assert.Equal("Current Assigned Name", views[assignedItemId].LocationName);
        Assert.Equal("Dropped Shop", views[droppedItemId].LocationName);

        // Corrupt retained-locations.json: unassigned lookup must still throw InvalidDataException.
        await File.WriteAllTextAsync(tablet.Workspace().RetainedLocationsPath, "{corrupt");
        await Assert.ThrowsAsync<InvalidDataException>(() => unsent.ReadViewsAsync());
        Assert.Throws<InvalidDataException>(() => unsent.ReadViews());
    }

    [Fact]
    public async Task Should_NotReadRetention_When_AllNonEmptyLocationIdsAreAssigned()
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 1, products: 1, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(snapshot);

        Guid assignedItemId = Guid.NewGuid();
        Guid emptyGuidItemId = Guid.NewGuid();
        Guid missingLocationItemId = Guid.NewGuid();
        Assert.True(new CallStore(tablet.Workspace(), tablet.Clock).Save(assignedItemId, snapshot.Locations[0].Id,
            new(CallChannel.InPerson, "Assigned only")).Succeeded);
        SaveUnsent(emptyGuidItemId, JsonSerializer.Serialize(new { locationId = Guid.Empty, channel = nameof(CallChannel.Phone) }));
        SaveUnsent(missingLocationItemId, JsonSerializer.Serialize(new { channel = nameof(CallChannel.Phone) }));

        // Corrupt retained-locations.json to prove it is skipped when all non-empty IDs match active locations.
        await File.WriteAllTextAsync(tablet.Workspace().RetainedLocationsPath, "{corrupt");

        UnsentStore unsent = new(tablet.Workspace());
        Dictionary<Guid, UnsentView> views = (await unsent.ReadViewsAsync()).ToDictionary(view => view.Item.Id);
        Assert.Equal(snapshot.Locations[0].Name, views[assignedItemId].LocationName);
        Assert.Equal("Shop details unavailable", views[emptyGuidItemId].LocationName);
        Assert.Equal("Shop details unavailable", views[missingLocationItemId].LocationName);
    }

    [Fact]
    public async Task Should_ResolveLargeMixedQueueWithProductAvailability_When_MeasuringReadViewsAsync()
    {
        const int assignedCount = 40;
        const int unassignedCount = 40;
        const int unavailableProducts = 400;

        TabletSnapshot initial = Snapshots.Build("colm", locations: assignedCount + unassignedCount,
            products: unavailableProducts, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        SnapshotProduct[] productsWithAvailability = initial.Products
            .Select((product, index) => product with
            {
                AvailabilityState = index % 2 == 0 ? ProductAvailabilityState.Unavailable : ProductAvailabilityState.TemporarilyUnavailable,
                ExpectedBack = index % 2 == 0 ? null : new DateOnly(2026, 11, 15)
            }).ToArray();
        initial = initial with { Products = productsWithAvailability };
        await tablet.SyncAsync(initial);

        CallStore calls = new(tablet.Workspace(), tablet.Clock);
        Dictionary<Guid, string> expectedNames = [];
        for (int i = 0; i < initial.Locations.Count; i++)
        {
            Guid itemId = Guid.NewGuid();
            SnapshotLocation shop = initial.Locations[i];
            Assert.True(calls.Save(itemId, shop.Id, new(CallChannel.InPerson, $"Call {i}")).Succeeded);
            expectedNames[itemId] = shop.Name;
        }

        // Drop the second half of shops so they are resolved via retention while the first half remain assigned.
        SnapshotLocation[] keptLocations = initial.Locations.Take(assignedCount).ToArray();
        TabletSnapshot next = initial with
        {
            Manifest = initial.Manifest with { Counts = initial.Manifest.Counts with { Locations = keptLocations.Length } },
            Locations = keptLocations
        };
        await tablet.SyncAsync(next);

        UnsentStore unsent = new(tablet.Workspace());
        IReadOnlyList<UnsentView> warmup = await unsent.ReadViewsAsync();
        Assert.Equal(expectedNames.Count, warmup.Count);
        foreach (UnsentView view in warmup) Assert.Equal(expectedNames[view.Item.Id], view.LocationName);

        const int iterations = 10;
        Stopwatch watch = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            IReadOnlyList<UnsentView> views = await unsent.ReadViewsAsync();
            Assert.Equal(expectedNames.Count, views.Count);
        }
        watch.Stop();
        output.WriteLine($"ReadViewsAsync ({assignedCount} assigned + {unassignedCount} unassigned, {unavailableProducts} productAvailability entries): {watch.Elapsed.TotalMilliseconds / iterations:F2} ms/call ({watch.Elapsed.TotalMilliseconds:F1} ms total over {iterations} runs)");
    }
}
