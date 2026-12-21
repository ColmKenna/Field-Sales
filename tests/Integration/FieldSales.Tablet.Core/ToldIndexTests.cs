using System.Net;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>Unsent format 7: secondary indexes on <c>told</c> (<c>told_order</c> and partial <c>told_pending</c>) and scoped
/// reads so Home, Not Supplied, Call save, and Sync skip historical told records.</summary>
[Trait("Category", "Integration")]
public sealed class ToldIndexTests : IDisposable
{
    private static readonly Guid OrderA = new("7a1f2b30-0000-0000-0000-000000000101");
    private static readonly Guid OrderB = new("7a1f2b30-0000-0000-0000-000000000102");
    private static readonly Guid OrderC = new("7a1f2b30-0000-0000-0000-000000000103");
    private static readonly Guid LineA1 = new("8b2e3c40-0000-0000-0000-000000000101");
    private static readonly Guid LineB1 = new("8b2e3c40-0000-0000-0000-000000000102");
    private static readonly Guid LineC1 = new("8b2e3c40-0000-0000-0000-000000000103");
    private static readonly DateTimeOffset RemovedAt = new(2026, 9, 30, 16, 0, 0, TimeSpan.Zero);
    private readonly TestTablet tablet = new();

    public void Dispose() => tablet.Dispose();

    private UnsentStore Unsent() => new(tablet.Workspace());
    private NotSuppliedOrders NotSupplied() => new(tablet.Workspace(), tablet.Clock);

    private static TabletSnapshot SnapshotWithRemovals(params SnapshotRemovedLine[] removed)
    {
        TabletSnapshot baseSnap = Snapshots.Build("colm", locations: 3, products: 1, version: SnapshotContract.CurrentVersion);
        return baseSnap with
        {
            SentOrders =
            [
                new(OrderA, baseSnap.Locations[0].Id, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 21)),
                new(OrderB, baseSnap.Locations[1].Id, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 22)),
                new(OrderC, baseSnap.Locations[2].Id, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 23))
            ],
            RemovedLines = removed,
            Manifest = baseSnap.Manifest with { Counts = baseSnap.Manifest.Counts with { SentOrders = 3, RemovedLines = removed.Length } }
        };
    }

    private static SnapshotRemovedLine Removed(Guid orderId, Guid lineId, string product) =>
        new(orderId, lineId, product, "no longer available", RemovedAt, null);

    private List<string> ExplainQueryPlan(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = SqliteEngine.Open(tablet.Workspace().UnsentPath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach ((string name, object value) in parameters) command.Parameters.AddWithValue(name, value);
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> details = [];
        while (reader.Read()) details.Add(reader.GetString(3));
        return details;
    }

    [Fact]
    public async Task Should_UseToldOrderAndToldPendingIndexes_When_ScopedQueriesRun()
    {
        await tablet.SyncAsync(SnapshotWithRemovals(Removed(OrderA, LineA1, "Item A")));
        NotSupplied().Tell(OrderA);

        List<string> pendingPlan = ExplainQueryPlan(
            "SELECT json, saved_utc, sent_utc, refusal FROM told WHERE sent_utc IS NULL AND refused_utc IS NULL ORDER BY rowid");
        List<string> ordersPlan = ExplainQueryPlan(
            "SELECT json, saved_utc, sent_utc, refusal FROM told WHERE order_id IN (SELECT value FROM json_each($ids)) ORDER BY rowid",
            ("$ids", $"[\"{OrderA}\"]"));

        Assert.Contains(pendingPlan, line => line.Contains("USING INDEX told_pending", StringComparison.Ordinal));
        Assert.DoesNotContain(pendingPlan, line => line.Contains("USE TEMP B-TREE FOR ORDER BY", StringComparison.Ordinal));
        Assert.Contains(ordersPlan, line => line.Contains("USING INDEX told_order", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_UpgradeFromFormat6To7AndPreserveNotSuppliedAndUploadBehavior_When_Format6DatabaseIsOpened()
    {
        TabletSnapshot snap = SnapshotWithRemovals(
            Removed(OrderA, LineA1, "Item A"),
            Removed(OrderB, LineB1, "Item B"),
            Removed(OrderC, LineC1, "Item C"));
        await tablet.SyncAsync(snap);

        // Create a sent told record (OrderA), a refused told record (OrderB), and a pending told record (OrderC).
        TabletTold toldA = NotSupplied().Tell(OrderA)!;
        FakeReceiver receiver = new(tablet.Server);
        tablet.Server.RespondToUpload = receiver.Respond;
        await tablet.SyncAsync(snap);

        TabletTold toldB = NotSupplied().Tell(OrderB)!;
        tablet.Server.RespondToUpload = _ => new(HttpStatusCode.BadRequest) { Content = new StringContent("""{"fault":"told-invalid"}""") };
        await tablet.SyncAsync(snap);

        // Undo toldA (creates a pending Undo row for OrderA) and tell OrderC (pending Told row).
        Assert.True(NotSupplied().Undo(toldA));
        TabletTold toldC = NotSupplied().Tell(OrderC)!;

        IReadOnlyList<StoredTold> beforeAll = Unsent().ReadTold();
        IReadOnlyList<NotSuppliedOrder> beforeOrders = NotSupplied().Read();
        IReadOnlyDictionary<Guid, SentRemoval> beforeSentB = NotSupplied().ForSentOrder(OrderB);

        // Downgrade to format 6 (drop told indexes, set user_version = 6).
        using (SqliteConnection connection = SqliteEngine.Open(tablet.Workspace().UnsentPath))
            SqliteEngine.Execute(connection, UnsentFormats.DropToldIndexes + "PRAGMA user_version=6;");

        // Opening triggers format 6 -> 7 upgrade without losing any told rows.
        IReadOnlyList<NotSuppliedOrder> afterOrders = NotSupplied().Read();
        IReadOnlyDictionary<Guid, SentRemoval> afterSentB = NotSupplied().ForSentOrder(OrderB);
        IReadOnlyList<StoredTold> afterAll = Unsent().ReadTold();

        Assert.Equal(beforeAll.Select(row => row.Record.Id), afterAll.Select(row => row.Record.Id));
        Assert.Equal(beforeOrders.Select(order => order.OrderId), afterOrders.Select(order => order.OrderId));
        Assert.Equal([OrderA], afterOrders.Select(order => order.OrderId)); // OrderA was undone; OrderB (refused) and OrderC (pending) stay told.
        Assert.Equal(beforeSentB, afterSentB);
        Assert.NotNull(afterSentB[LineB1].Told); // Refused record still stands on the tablet.

        // Verify PRAGMA user_version is 7 and indexes exist.
        using (SqliteConnection check = SqliteEngine.Open(tablet.Workspace().UnsentPath))
        {
            using SqliteCommand version = check.CreateCommand();
            version.CommandText = "PRAGMA user_version";
            Assert.Equal(7L, (long)version.ExecuteScalar()!);
        }
        List<string> pendingPlan = ExplainQueryPlan(
            "SELECT json, saved_utc, sent_utc, refusal FROM told WHERE sent_utc IS NULL AND refused_utc IS NULL ORDER BY rowid");
        Assert.Contains(pendingPlan, line => line.Contains("USING INDEX told_pending", StringComparison.Ordinal));

        // Only the two pending rows (Undo for OrderA, Told for OrderC) should upload, in rowid order.
        FakeReceiver afterReceiver = new(tablet.Server);
        tablet.Server.RespondToUpload = afterReceiver.Respond;
        await tablet.SyncAsync(snap);

        Assert.Equal(2, afterReceiver.Arrivals.Count);
        Assert.Equal(toldC.Id, afterReceiver.Arrivals[1]);
        Assert.DoesNotContain(toldA.Id, afterReceiver.Arrivals);
        Assert.DoesNotContain(toldB.Id, afterReceiver.Arrivals);
        Assert.Empty(Unsent().ReadPendingTold());
    }

    [Fact]
    public async Task Should_PreserveRowidOrderingAndIncludeSentAndRefusedRows_When_ReadingScopedTold()
    {
        TabletSnapshot snap = SnapshotWithRemovals(
            Removed(OrderA, LineA1, "Item A"),
            Removed(OrderB, LineB1, "Item B"),
            Removed(OrderC, LineC1, "Item C"));
        await tablet.SyncAsync(snap);

        // OrderA: Tell -> Upload (sent) -> Undo -> Upload (sent)
        TabletTold firstA = NotSupplied().Tell(OrderA)!;
        FakeReceiver receiver = new(tablet.Server);
        tablet.Server.RespondToUpload = receiver.Respond;
        await tablet.SyncAsync(snap);
        Assert.True(NotSupplied().Undo(firstA));
        await tablet.SyncAsync(snap);

        // OrderB: Tell -> Refused
        TabletTold refusedB = NotSupplied().Tell(OrderB)!;
        tablet.Server.RespondToUpload = _ => new(HttpStatusCode.BadRequest) { Content = new StringContent("""{"fault":"told-invalid"}""") };
        await tablet.SyncAsync(snap);

        // OrderA: Tell again (stays pending)
        TabletTold secondA = NotSupplied().Tell(OrderA)!;

        // ReadPendingTold returns only secondA (not sent rows or refusedB).
        StoredTold pending = Assert.Single(Unsent().ReadPendingTold());
        Assert.Equal(secondA.Id, pending.Record.Id);

        // ReadToldForOrders([OrderA, OrderB]) returns all 3 OrderA rows + refusedB in rowid order, excluding OrderC.
        IReadOnlyList<StoredTold> scoped = Unsent().ReadToldForOrders([OrderA, OrderB]);
        Assert.Equal(4, scoped.Count);
        Assert.Equal(firstA.Id, scoped[0].Record.Id);
        Assert.Equal(ToldKind.Undo, scoped[1].Record.Kind);
        Assert.Equal(refusedB.Id, scoped[2].Record.Id);
        Assert.NotNull(scoped[2].Refusal);
        Assert.Equal(secondA.Id, scoped[3].Record.Id);

        // Call at shop 2 (OrderC) creates a told record only for OrderC.
        Assert.True(new CallStore(tablet.Workspace(), tablet.Clock).Save(Guid.NewGuid(), snap.Locations[2].Id,
            new(CallChannel.InPerson, "Spoke to manager")).Succeeded);
        Assert.Empty(NotSupplied().Read());
        Assert.Single(Unsent().ReadToldForOrders([OrderC]));
    }

    [Fact]
    public async Task Should_NotCreateUnsentDatabase_When_NoRemovedLinesOrEmptyOrderIds()
    {
        await tablet.SyncAsync(Snapshots.Build("colm", locations: 1, products: 1, version: SnapshotContract.CurrentVersion));
        Assert.False(File.Exists(tablet.Workspace().UnsentPath));

        Assert.Empty(Unsent().ReadPendingTold());
        Assert.Empty(Unsent().ReadToldForOrders([]));
        Assert.Empty(Unsent().ReadToldForOrders([OrderA]));
        Assert.Empty(NotSupplied().Read());
        Assert.Null(NotSupplied().Tell(OrderA));
        Assert.Empty(NotSupplied().ForSentOrder(OrderA));
        _ = new HomeRecordReader(tablet.Workspace(), tablet.Clock).Read();

        Assert.False(File.Exists(tablet.Workspace().UnsentPath));
    }
}
