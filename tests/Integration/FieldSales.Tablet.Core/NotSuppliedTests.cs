using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-081 (T-8.5.1, REP-US-003 S8–S16): Home's "not supplied" count, the list behind it, Told them and Undo, the Call
/// backstop, and told records surviving Sync. Scenario numbers are the plan's agreed list.</summary>
[Trait("Category", "Integration")]
public sealed partial class NotSuppliedTests : IDisposable
{
    private static readonly Guid QuinnsOrder = new("7a1f2b30-0000-0000-0000-000000000081");
    private static readonly Guid CareysOrder = new("7a1f2b30-0000-0000-0000-000000000082");
    private static readonly Guid Spf30 = new("8b2e3c40-0000-0000-0000-000000000081");
    private static readonly Guid NappyWipes = new("8b2e3c40-0000-0000-0000-000000000082");
    private static readonly Guid HandCream = new("8b2e3c40-0000-0000-0000-000000000083");
    private static readonly DateTimeOffset RemovedAt = new(2026, 9, 30, 16, 0, 0, TimeSpan.Zero);
    private readonly TestTablet tablet = new();

    public void Dispose() => tablet.Dispose();

    // Quinn's Centra (shop 0) has an order taken Tue 22 Sep, and Carey's Pharmacy (shop 1) one taken Mon 21 Sep, both accepted.
    private static TabletSnapshot Day(params SnapshotRemovedLine[] removed)
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 3, products: 2, version: SnapshotContract.CurrentVersion);
        SnapshotLocation[] shops = [snapshot.Locations[0] with { Name = "Quinn's Centra" }, snapshot.Locations[1] with { Name = "Carey's Pharmacy" },
            snapshot.Locations[2]];
        return snapshot with
        {
            Locations = shops,
            SentOrders =
            [
                new(QuinnsOrder, shops[0].Id, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 22)),
                new(CareysOrder, shops[1].Id, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 21))
            ],
            RemovedLines = removed,
            Manifest = snapshot.Manifest with { Counts = snapshot.Manifest.Counts with { SentOrders = 2, RemovedLines = removed.Length } }
        };
    }

    private static SnapshotRemovedLine Removed(Guid order, Guid line, string product, string reason = "no longer available",
        DateTimeOffset? told = null) => new(order, line, product, reason, RemovedAt, told);

    // Both orders with lines removed: SPF30 and Nappy Wipes at Quinn's, Hand Cream at Carey's.
    private static TabletSnapshot Removals() => Day(Removed(QuinnsOrder, Spf30, "SPF30 Sun Lotion 200ml"),
        Removed(QuinnsOrder, NappyWipes, "Nappy Wipes 64pk", "no longer in an active range"), Removed(CareysOrder, HandCream, "Hand Cream 75ml"));

    private NotSuppliedOrders NotSupplied() => new(tablet.Workspace(), tablet.Clock);

    private IReadOnlyList<HomeCounter> Counters() => new HomeRecordReader(tablet.Workspace(), tablet.Clock).Read().Counters;

    private static HomeCounter Unsent(int count = 0) => new("unsent", "Unsent", count, "/sync");

    private static HomeCounter Count(int orders) => new("not-supplied", "Not supplied", orders, "/not-supplied");

    [Fact] // Scenario 1 (S8)
    public async Task Should_CountTheOrder_When_ASyncBringsARemovedLine()
    {
        await tablet.SyncAsync(Day());
        Assert.Equal([Unsent()], Counters());

        await tablet.SyncAsync(Removals());

        Assert.Equal([Unsent(), Count(2)], Counters());
    }

    [Fact] // Scenario 2 (S11)
    public async Task Should_ShowNoNotSuppliedCount_When_NoLineWasRemoved()
    {
        await tablet.SyncAsync(Day());
        Assert.Equal([Unsent()], Counters());

        // On a replacement tablet, an order the rep already told the shop about arrives told.
        await tablet.SyncAsync(Day(Removed(CareysOrder, HandCream, "Hand Cream 75ml", told: RemovedAt.AddHours(2))));

        Assert.Equal([Unsent()], Counters());
        Assert.Empty(NotSupplied().Read());
    }

    [Fact] // Scenario 13
    public async Task Should_ShowNoCount_When_TheSnapshotIsFromBefore19()
    {
        TabletSnapshot day = Snapshots.Build("colm", locations: 2, products: 2, version: "1.8");
        await tablet.SyncAsync(day with
        {
            SentOrders = [new(QuinnsOrder, day.Locations[0].Id, SnapshotOrderStatuses.Accepted)],
            Manifest = day.Manifest with { Counts = day.Manifest.Counts with { SentOrders = 1 } }
        });

        Assert.Equal([Unsent()], Counters());
        Assert.Empty(NotSupplied().Read());
    }

    [Fact] // WI-081 D6: the format 8 upgrade keeps the downloaded day; the next 1.9 Sync brings the removed lines.
    public async Task Should_KeepTheDayAndStartCounting_When_TheTabletDatabaseUpgradesToFormat8()
    {
        ActiveSnapshot before = await tablet.SyncAsync(Day());
        using (SqliteConnection connection = new($"Data Source={tablet.Workspace().SnapshotPath};Pooling=False"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE removed_lines; ALTER TABLE sent_orders DROP COLUMN taken_on; PRAGMA user_version=7;";
            command.ExecuteNonQuery();
        }

        SnapshotStore upgraded = new(tablet.Workspace(), tablet.Clock);

        Assert.Equal(before.Generation, upgraded.ReadActive()!.Generation);
        Assert.Equal(SnapshotOrderStatuses.Accepted, upgraded.ReadSentOrderStatus(QuinnsOrder)!.Status);
        Assert.Equal([Unsent()], Counters());
        await tablet.SyncAsync(Removals());
        Assert.Equal([Unsent(), Count(2)], Counters());
    }

    [Fact] // WI-081 D9: oldest order first, each with its Location, date taken, and its lines in captured order
    public async Task Should_ReadEachOrderWithItsShopDateAndLines_When_LinesWereRemoved()
    {
        await tablet.SyncAsync(Removals());

        IReadOnlyList<NotSuppliedOrder> orders = NotSupplied().Read();

        Assert.Equal(["Carey's Pharmacy · Order Mon 21 Sep", "Quinn's Centra · Order Tue 22 Sep"], orders.Select(order => order.Title));
        Assert.Equal([new NotSuppliedLine(Spf30, "SPF30 Sun Lotion 200ml", "no longer available"),
            new NotSuppliedLine(NappyWipes, "Nappy Wipes 64pk", "no longer in an active range")], orders[1].Lines);
    }

    [Theory] // WI-081 D6: a removed line must belong to an accepted order the snapshot carries
    [InlineData("count wrong")]
    [InlineData("line of a pending order")]
    [InlineData("line of an unknown order")]
    [InlineData("no product name")]
    [InlineData("repeated line")]
    [InlineData("family missing")]
    [InlineData("removed lines on 1.8")]
    public async Task Should_RefuseTheSnapshot_When_ARemovedLineIsMalformed(string fault)
    {
        ActiveSnapshot before = await tablet.SyncAsync(Day());
        JsonObject json = JsonSerializer.SerializeToNode(Removals(), SnapshotContract.JsonOptions)!.AsObject();
        JsonArray removed = json["removedLines"]!.AsArray();
        JsonNode counts = json["manifest"]!["counts"]!;
        string version = SnapshotContract.CurrentVersion;
        switch (fault)
        {
            case "count wrong": counts["removedLines"] = 2; break;
            case "line of a pending order": json["sentOrders"]![0]!["status"] = SnapshotOrderStatuses.Pending; break;
            case "line of an unknown order": removed[0]!["orderId"] = Guid.NewGuid().ToString(); break;
            case "no product name": removed[0]!["productName"] = " "; break;
            case "repeated line": removed.Add(removed[0]!.DeepClone()); counts["removedLines"] = 4; break;
            case "family missing": json.Remove("removedLines"); counts["removedLines"] = 0; break;
            case "removed lines on 1.8": version = "1.8"; json["manifest"]!["version"] = version; break;
        }
        tablet.Server.Serve(EncodedSnapshot.FromJson(Encoding.UTF8.GetBytes(json.ToJsonString()), version));

        SyncOutcome outcome = await tablet.Sync().SyncAsync();

        Assert.Equal(SyncStatus.Failed, outcome.Status);
        Assert.Equal(before.Generation, new SnapshotStore(tablet.Workspace(), tablet.Clock).ReadActive()!.Generation);
    }
}
