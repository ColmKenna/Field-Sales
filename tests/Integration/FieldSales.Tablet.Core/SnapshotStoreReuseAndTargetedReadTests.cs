using System.Collections.Concurrent;
using System.Diagnostics;
using FieldSales.Calls.Contracts;
using FieldSales.Pricing;
using FieldSales.Snapshot.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Integration")]
public sealed class SnapshotStoreReuseAndTargetedReadTests(ITestOutputHelper output)
{
    private static TabletApp CreateApp(SessionTablet tablet) => new(tablet.Device,
        new(tablet.Server.Client(), tablet.Identity.Client()), new TestSpace(), tablet.Clock, NullLogger<TabletApp>.Instance);

    private static bool IsPreflightQuery(string sql) =>
        sql.Contains("sqlite_version()", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("sqlite_source_id()", StringComparison.OrdinalIgnoreCase);

    private static bool IsStagedRetireUpdate(string sql) =>
        sql.Contains("UPDATE generations", StringComparison.OrdinalIgnoreCase);

    private static bool IsUserVersionCheck(string sql) =>
        sql.Contains("PRAGMA user_version", StringComparison.OrdinalIgnoreCase);

    private static bool IsFullLocationsScan(string sql) =>
        sql.Contains("FROM locations", StringComparison.OrdinalIgnoreCase)
        && sql.Contains("ORDER BY l.name", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task Should_ReuseOneSnapshotStorePerWorkspaceAndSkipPreflightAndStagedUpdate_When_ReadingRepeatedly()
    {
        using SessionTablet tablet = new();
        using TabletApp app = CreateApp(tablet);
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 12, products: 10, version: SnapshotContract.CurrentVersion);
        tablet.Server.Serve(EncodedSnapshot.From(snapshot));
        Assert.True((await tablet.Sync("colm").SyncAsync()).Completed);

        Guid shopId = snapshot.Locations[0].Id;
        Guid productId = snapshot.Products[0].Id;

        // First open for this rep constructs and caches SnapshotStore (running Preflight + staged retire once).
        ConcurrentQueue<string> firstOpenSql = new();
        using (SqliteEngine.TraceSql(firstOpenSql.Enqueue))
        {
            HomeSummary initial = app.ReadHomeSummary("colm");
            Assert.Equal(12, initial.LocationCount);
        }
        Assert.Contains(firstOpenSql, IsPreflightQuery);
        Assert.Contains(firstOpenSql, IsStagedRetireUpdate);
        SnapshotStore cached = app.Snapshot("colm");

        // Steady-state reads must reuse the same SnapshotStore and run zero Preflight, user_version, or UPDATE generations queries.
        ConcurrentQueue<string> steadyStateSql = new();
        using (SqliteEngine.TraceSql(steadyStateSql.Enqueue))
        {
            HomeSummary summary = app.ReadHomeSummary("colm");
            HomeSummary asyncSummary = await app.ReadHomeSummaryAsync("colm");
            HomeDayRecord record = app.ReadHomeRecord("colm");
            OfflineLocationDetail? detail = app.ReadLocation("colm", shopId);
            LocationPrices prices = app.ReadLocationPrices("colm", shopId);
            ProductSearchIndex index = app.ReadProductIndex("colm");
            SnapshotProductLookup lookup = app.ReadProductLookup("colm", [productId], includePrices: true);
            var quantities = app.ReadOrderedQuantities("colm", shopId, index);
            _ = app.ReadCarriedLow("colm", shopId, Guid.NewGuid(), index);
            StockCheckStart stock = app.ReadStockCheckStart("colm", shopId);

            Assert.Equal(12, summary.LocationCount);
            Assert.Equal(12, asyncSummary.LocationCount);
            Assert.NotNull(record);
            Assert.NotNull(detail);
            Assert.NotNull(prices);
            Assert.Equal(10, index.Count);
            Assert.Equal(1, lookup.Count);
            Assert.NotNull(quantities);
            Assert.Equal(10, stock.Products.Count);
        }

        Assert.Same(cached, app.Snapshot("colm"));
        Assert.DoesNotContain(steadyStateSql, IsPreflightQuery);
        Assert.DoesNotContain(steadyStateSql, IsStagedRetireUpdate);
        Assert.DoesNotContain(steadyStateSql, IsUserVersionCheck);

        // Per-rep workspace isolation: another rep gets a distinct SnapshotStore instance.
        SnapshotStore otherRep = app.Snapshot("aoife");
        Assert.NotSame(cached, otherRep);

        // Session change clears cached stores, so the next open constructs a fresh store and runs Preflight/UPDATE once.
        Assert.True(await app.SignOutAsync(app.SessionVersion));
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        ConcurrentQueue<string> afterSignInSql = new();
        using (SqliteEngine.TraceSql(afterSignInSql.Enqueue))
        {
            HomeSummary after = app.ReadHomeSummary("colm");
            Assert.Equal(12, after.LocationCount);
        }
        SnapshotStore recreated = app.Snapshot("colm");
        Assert.NotSame(cached, recreated);
        Assert.Contains(afterSignInSql, IsPreflightQuery);
        Assert.Contains(afterSignInSql, IsStagedRetireUpdate);

        // Dispose clears cached stores too.
        app.Dispose();
        Assert.NotSame(recreated, app.Snapshot("colm"));
    }

    [Fact]
    public async Task Should_ResolvePlannedAssignedRetainedAndMissingLocationsIdentically_And_QueryZeroLocationsWhenEmpty()
    {
        using TestTablet tablet = new();
        TabletSnapshot initial = Snapshots.Build("colm", locations: 10, products: 4, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(initial);

        RepWorkspace workspace = tablet.Workspace();
        SnapshotStore store = new(workspace, tablet.Clock);
        HomeRecordReader reader = new(workspace, tablet.Clock);

        // With no work and no planned visits, HomeRecordReader.Read must not query the locations table at all.
        ConcurrentQueue<string> emptySql = new();
        using (SqliteEngine.TraceSql(emptySql.Enqueue))
        {
            HomeDayRecord empty = reader.Read(planned: null, snapshotStore: store);
            Assert.Empty(empty.Sections[0].Locations);
            Assert.Empty(empty.Sections[1].Locations);
        }
        Assert.DoesNotContain(emptySql, sql => sql.Contains("FROM locations", StringComparison.OrdinalIgnoreCase));

        // Capture work at:
        // - assignedShop (stays active)
        // - retainedShop (dropped in next sync, still has unsent call -> retained identity)
        // - missingShop (dropped in next sync, call already sent -> "Shop details unavailable")
        SnapshotLocation assignedShop = initial.Locations[0];
        SnapshotLocation retainedShop = initial.Locations[1];
        SnapshotLocation missingShop = initial.Locations[2];

        CallStore calls = new(workspace, tablet.Clock);
        OrderStore orders = new(workspace, tablet.Clock);
        UnsentStore unsent = new(workspace);

        Assert.True(calls.Save(Guid.NewGuid(), assignedShop.Id, new(CallChannel.InPerson, "Assigned visit")).Succeeded);
        Assert.True(orders.AddLine(Guid.NewGuid(), assignedShop.Id, initial.Products[0].Id, 2).Succeeded);
        Assert.True(calls.Save(Guid.NewGuid(), retainedShop.Id, new(CallChannel.Phone, "Unsent at dropped shop")).Succeeded);
        Guid sentMissingCallId = Guid.NewGuid();
        Assert.True(calls.Save(sentMissingCallId, missingShop.Id, new(CallChannel.Phone, "Sent at dropped shop")).Succeeded);
        Assert.True(unsent.MarkSent(sentMissingCallId, tablet.Clock.GetUtcNow()));

        // Next snapshot drops retainedShop and missingShop, keeping assignedShop and the remaining 7 shops.
        SnapshotLocation[] nextLocations = [assignedShop, .. initial.Locations.Skip(3)];
        TabletSnapshot next = initial with
        {
            Manifest = initial.Manifest with { Counts = initial.Manifest.Counts with { Locations = nextLocations.Length } },
            Locations = nextLocations
        };
        await tablet.SyncAsync(next);

        // Planned visits:
        // 1. assignedShop with a stale planned name (active snapshot must win!)
        // 2. plannedOnlyShop not in snapshot (planned entry must be used!)
        HomeLocation stalePlannedAssigned = new(assignedShop.Id, "Stale Planned Name", "Stale Town", "Stale Customer");
        HomeLocation plannedOnlyShop = new(Guid.NewGuid(), "Planned Only Shop", "Galway", "Galway Pharmacy");

        ConcurrentQueue<string> targetedSql = new();
        HomeDayRecord record;
        using (SqliteEngine.TraceSql(targetedSql.Enqueue))
            record = reader.Read([stalePlannedAssigned, plannedOnlyShop], store);

        // Planned section preserves order, snapshot-over-planned precedence, and planned-only fallback.
        Assert.Equal(2, record.Sections[0].Locations.Count);
        HomeDayLocation plannedAssignedRow = record.Sections[0].Locations[0];
        Assert.Equal(assignedShop.Id, plannedAssignedRow.Location.Id);
        Assert.Equal(assignedShop.Name, plannedAssignedRow.Location.Name);
        Assert.Equal(assignedShop.Town.Name, plannedAssignedRow.Location.TownName);
        Assert.Equal(assignedShop.CustomerName, plannedAssignedRow.Location.CustomerName);
        Assert.True(plannedAssignedRow.IsPlanned);
        Assert.True(plannedAssignedRow.Done);
        Assert.Single(plannedAssignedRow.Calls);
        Assert.Single(plannedAssignedRow.Orders);

        HomeDayLocation plannedOnlyRow = record.Sections[0].Locations[1];
        Assert.Equal(plannedOnlyShop, plannedOnlyRow.Location);
        Assert.True(plannedOnlyRow.IsPlanned);
        Assert.False(plannedOnlyRow.Done);

        // Unplanned section resolves retained identity and missing fallback identically to full scan.
        Dictionary<Guid, HomeDayLocation> unplannedById = record.Sections[1].Locations.ToDictionary(row => row.Location.Id);
        Assert.Equal(2, unplannedById.Count);
        Assert.Equal(retainedShop.Name, unplannedById[retainedShop.Id].Location.Name);
        Assert.Equal(retainedShop.Town.Name, unplannedById[retainedShop.Id].Location.TownName);
        Assert.Equal(retainedShop.CustomerName, unplannedById[retainedShop.Id].Location.CustomerName);
        Assert.Equal("Shop details unavailable", unplannedById[missingShop.Id].Location.Name);
        Assert.True(unplannedById[missingShop.Id].Done);

        // Targeted lookup uses json_each and never runs a full sorted locations scan.
        Assert.Contains(targetedSql, sql => sql.Contains("json_each", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(targetedSql, IsFullLocationsScan);
        Assert.DoesNotContain(targetedSql, IsPreflightQuery);
        Assert.DoesNotContain(targetedSql, IsStagedRetireUpdate);
    }

    [Fact]
    public async Task Should_WaitForActiveApplyAndReturnNewCount_When_ReadActiveSummaryAsyncArrivesDuringApply()
    {
        using TestTablet tablet = new();
        await tablet.SyncAsync(Snapshots.Build("colm", locations: 2, products: 5));
        EncodedSnapshot next = EncodedSnapshot.From(Snapshots.Build("colm", locations: 3, products: 5, label: "N"));
        string gzip = Path.Combine(tablet.Root, "next-summary.gz");
        await File.WriteAllBytesAsync(gzip, next.Gzip);

        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SnapshotStore store = new(tablet.Workspace(), tablet.Clock);
        Task<ActiveSnapshot> applying = store.ApplyAsync(gzip, next.Expected, new()
        {
            AtBoundary = boundary =>
            {
                if (boundary != "before-activation") return;
                reached.SetResult();
                release.Task.Wait();
            }
        });
        await reached.Task;

        Task<ActiveSnapshotSummary> reading = store.ReadActiveSummaryAsync();
        release.SetResult();

        ActiveSnapshot applied = await applying;
        ActiveSnapshotSummary summary = await reading;
        Assert.Equal(applied.Generation, summary.Active!.Generation);
        Assert.Equal(3, summary.LocationCount);
    }

    [Fact]
    public async Task Should_MeasureLowerLatencyAndQueryCounts_When_BenchmarkingHomeSyncAndNewOrderOn300Locations()
    {
        using SessionTablet tablet = new();
        using TabletApp app = CreateApp(tablet);
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 300, products: 100, version: SnapshotContract.CurrentVersion);
        tablet.Server.Serve(EncodedSnapshot.From(snapshot));
        Assert.True((await tablet.Sync("colm").SyncAsync()).Completed);

        RepWorkspace workspace = tablet.Device.Workspace("colm");
        Guid shop0 = snapshot.Locations[0].Id;
        Guid shop1 = snapshot.Locations[1].Id;
        Guid product0 = snapshot.Products[0].Id;
        CallStore calls = new(workspace, tablet.Clock);
        OrderStore orders = new(workspace, tablet.Clock);
        Assert.True(calls.Save(Guid.NewGuid(), shop0, new(CallChannel.InPerson, "Bench call 1")).Succeeded);
        Assert.True(orders.AddLine(Guid.NewGuid(), shop0, product0, 3).Succeeded);
        Assert.True(calls.Save(Guid.NewGuid(), shop1, new(CallChannel.Phone, "Bench call 2")).Succeeded);
        Guid orderId = Guid.NewGuid();
        Assert.True(orders.AddLine(orderId, shop1, product0, 5).Succeeded);

        // Warm up TabletApp cached SnapshotStore so post-fix measures steady-state reads.
        Assert.Equal(300, app.ReadHomeSummary("colm").LocationCount);
        Assert.Equal(2, app.ReadHomeRecord("colm").Sections[1].Locations.Count);

        const int iterations = 25;

        // Helper to run and count SQL statements for one operation.
        static async Task<(double AvgMs, int SqlCount, int PreflightCount, int UpdateCount, int FullLocationScans)> MeasureAsync(
            int runs, Func<Task> action)
        {
            // One warmup run
            await action();

            int sqlCount = 0, preflight = 0, updates = 0, fullScans = 0;
            using (SqliteEngine.TraceSql(sql =>
            {
                Interlocked.Increment(ref sqlCount);
                if (IsPreflightQuery(sql)) Interlocked.Increment(ref preflight);
                if (IsStagedRetireUpdate(sql)) Interlocked.Increment(ref updates);
                if (IsFullLocationsScan(sql)) Interlocked.Increment(ref fullScans);
            }))
            {
                await action();
            }

            Stopwatch watch = Stopwatch.StartNew();
            for (int i = 0; i < runs; i++) await action();
            watch.Stop();
            return (watch.Elapsed.TotalMilliseconds / runs, sqlCount, preflight, updates, fullScans);
        }

        DateOnly priceToday = BusinessCalendar.Today(tablet.Clock.GetUtcNow());

        // 1. Home load: baseline (exact legacy ReadHome + HomeRecordReader with 2 SnapshotStores + 2 full sorted locations scans)
        //    vs post-fix (cached SnapshotStore + ReadHomeSummary + targeted HomeRecordReader).
        DateOnly today = DateOnly.FromDateTime(tablet.Clock.GetLocalNow().DateTime);
        var homeBaseline = await MeasureAsync(iterations, () =>
        {
            SnapshotStore s1 = new(workspace, tablet.Clock);
            _ = s1.ReadActive();
            IReadOnlyList<HomeLocation> all = s1.ReadLocations();
            Assert.Equal(300, all.Count);
            _ = new UnsentStore(workspace).ReadHomeWork(today);
            SnapshotStore s2 = new(workspace, tablet.Clock);
            _ = s2.ReadRemovedLines();
            Dictionary<Guid, HomeLocation> identities = s2.ReadLocations().ToDictionary(row => row.Id);
            Assert.Equal(300, identities.Count);
            return Task.CompletedTask;
        });

        var homePostFix = await MeasureAsync(iterations, () =>
        {
            HomeSummary summary = app.ReadHomeSummary("colm");
            HomeDayRecord record = app.ReadHomeRecord("colm");
            Assert.Equal(300, summary.LocationCount);
            Assert.Equal(2, record.Sections[1].Locations.Count);
            return Task.CompletedTask;
        });

        // 2. Sync load: baseline (new SnapshotStore + ReadActiveLocationsAsync full scan) vs post-fix (cached SnapshotStore + ReadHomeSummaryAsync).
        var syncBaseline = await MeasureAsync(iterations, async () =>
        {
            var (_, locations) = await new SnapshotStore(workspace, tablet.Clock).ReadActiveLocationsAsync();
            Assert.Equal(300, locations.Count);
        });

        var syncPostFix = await MeasureAsync(iterations, async () =>
        {
            HomeSummary summary = await app.ReadHomeSummaryAsync("colm");
            Assert.Equal(300, summary.LocationCount);
        });

        // 3. NewOrder editable load (4 sequential SnapshotStore reads): baseline (4 new SnapshotStores) vs post-fix (1 cached SnapshotStore).
        var newOrderBaseline = await MeasureAsync(iterations, () =>
        {
            LocationPrices prices = new SnapshotStore(workspace, tablet.Clock).ReadLocationPrices(shop1, priceToday);
            ProductSearchIndex index = prices.Apply(new SnapshotStore(workspace, tablet.Clock).ReadProductIndex(priceToday));
            _ = new SnapshotStore(workspace, tablet.Clock).ReadOrderedQuantities(index.Generation, shop1);
            _ = CarriedGaps.Read(workspace, shop1, orderId, index);
            Assert.Equal(100, index.Count);
            return Task.CompletedTask;
        });

        var newOrderPostFix = await MeasureAsync(iterations, () =>
        {
            LocationPrices prices = app.ReadLocationPrices("colm", shop1);
            ProductSearchIndex index = prices.Apply(app.ReadProductIndex("colm"));
            _ = app.ReadOrderedQuantities("colm", shop1, index);
            _ = app.ReadCarriedLow("colm", shop1, orderId, index);
            Assert.Equal(100, index.Count);
            return Task.CompletedTask;
        });

        output.WriteLine($"[300 locations, 100 products, {iterations} iterations]");
        output.WriteLine($"Home load    | baseline: {homeBaseline.AvgMs:F2} ms, {homeBaseline.SqlCount} SQL ({homeBaseline.PreflightCount} preflight, {homeBaseline.UpdateCount} UPDATE, {homeBaseline.FullLocationScans} full loc scans) | post-fix: {homePostFix.AvgMs:F2} ms, {homePostFix.SqlCount} SQL ({homePostFix.PreflightCount} preflight, {homePostFix.UpdateCount} UPDATE, {homePostFix.FullLocationScans} full loc scans)");
        output.WriteLine($"Sync load    | baseline: {syncBaseline.AvgMs:F2} ms, {syncBaseline.SqlCount} SQL ({syncBaseline.PreflightCount} preflight, {syncBaseline.UpdateCount} UPDATE, {syncBaseline.FullLocationScans} full loc scans) | post-fix: {syncPostFix.AvgMs:F2} ms, {syncPostFix.SqlCount} SQL ({syncPostFix.PreflightCount} preflight, {syncPostFix.UpdateCount} UPDATE, {syncPostFix.FullLocationScans} full loc scans)");
        output.WriteLine($"NewOrder load| baseline: {newOrderBaseline.AvgMs:F2} ms, {newOrderBaseline.SqlCount} SQL ({newOrderBaseline.PreflightCount} preflight, {newOrderBaseline.UpdateCount} UPDATE) | post-fix: {newOrderPostFix.AvgMs:F2} ms, {newOrderPostFix.SqlCount} SQL ({newOrderPostFix.PreflightCount} preflight, {newOrderPostFix.UpdateCount} UPDATE)");

        Assert.Equal(0, homePostFix.PreflightCount);
        Assert.Equal(0, homePostFix.UpdateCount);
        Assert.Equal(0, homePostFix.FullLocationScans);
        Assert.True(homePostFix.SqlCount < homeBaseline.SqlCount);
        Assert.True(homePostFix.AvgMs < homeBaseline.AvgMs, $"Expected Home post-fix ({homePostFix.AvgMs:F2} ms) < baseline ({homeBaseline.AvgMs:F2} ms)");

        Assert.Equal(0, syncPostFix.PreflightCount);
        Assert.Equal(0, syncPostFix.UpdateCount);
        Assert.Equal(0, syncPostFix.FullLocationScans);
        Assert.True(syncPostFix.SqlCount < syncBaseline.SqlCount);
        Assert.True(syncPostFix.AvgMs < syncBaseline.AvgMs, $"Expected Sync post-fix ({syncPostFix.AvgMs:F2} ms) < baseline ({syncBaseline.AvgMs:F2} ms)");

        Assert.Equal(0, newOrderPostFix.PreflightCount);
        Assert.Equal(0, newOrderPostFix.UpdateCount);
        Assert.True(newOrderPostFix.SqlCount < newOrderBaseline.SqlCount);
        Assert.True(newOrderPostFix.AvgMs < newOrderBaseline.AvgMs, $"Expected NewOrder post-fix ({newOrderPostFix.AvgMs:F2} ms) < baseline ({newOrderBaseline.AvgMs:F2} ms)");
    }
}
