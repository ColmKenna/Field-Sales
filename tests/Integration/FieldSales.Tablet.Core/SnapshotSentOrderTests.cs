using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-075 (T-7.5.1): snapshot 1.7's sent order statuses on the tablet — keeping them, still reading 1.6 with none, and
/// refusing statuses that don't match their snapshot. The day already downloaded stays the rep's day when one is refused.</summary>
[Trait("Category", "Integration")]
public sealed class SnapshotSentOrderTests : IDisposable
{
    private static readonly Guid Pending = new("7a1f2b30-0000-0000-0000-000000000001");
    private static readonly Guid Rejected = new("7a1f2b30-0000-0000-0000-000000000002");
    private static readonly Guid Accepted = new("7a1f2b30-0000-0000-0000-000000000003");
    private static readonly Guid Line = new("8b2e3c40-0000-0000-0000-000000000001");
    private readonly TestTablet tablet = new();

    public void Dispose() => tablet.Dispose();

    // At Murphy's (shop 0): one Pending, one Rejected "Account on hold", one Accepted with 12 of a line sent on 10 Oct and 12 on 12 Oct.
    private static TabletSnapshot WithStatuses()
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 2, products: 3, version: SnapshotContract.CurrentVersion);
        Guid murphys = snapshot.Locations[0].Id;
        SnapshotSentOrder[] sent =
        [
            new(Pending, murphys, SnapshotOrderStatuses.Pending),
            new(Rejected, murphys, SnapshotOrderStatuses.Rejected, "Account on hold"),
            new(Accepted, murphys, SnapshotOrderStatuses.Accepted)
        ];
        SnapshotOrderDespatch[] despatches = [new(Accepted, Line, new DateOnly(2026, 10, 10), 12m), new(Accepted, Line, new DateOnly(2026, 10, 12), 12m)];
        return snapshot with
        {
            SentOrders = sent, OrderDespatches = despatches,
            Manifest = snapshot.Manifest with { Counts = snapshot.Manifest.Counts with { SentOrders = 3, OrderDespatches = 2 } }
        };
    }

    private SnapshotStore Store() => new(tablet.Workspace(), tablet.Clock);

    [Fact]
    public async Task Should_KeepTheSentStatuses_When_ASnapshotIsActivated()
    {
        TabletSnapshot snapshot = WithStatuses();

        await tablet.SyncAsync(snapshot);

        IReadOnlyDictionary<Guid, SentOrderStatus> murphys = Store().ReadSentOrderStatuses(snapshot.Locations[0].Id);
        Assert.Equal([Pending, Rejected, Accepted], murphys.Keys.Order());
        Assert.Equal((SnapshotOrderStatuses.Rejected, "Account on hold"), (murphys[Rejected].Status, murphys[Rejected].RejectionReason));
        Assert.Null(murphys[Pending].RejectionReason);
        SentOrderStatus accepted = Store().ReadSentOrderStatus(Accepted)!;
        Assert.Equal(snapshot.OrderDespatches, accepted.Despatches);
        Assert.Equal(snapshot.Manifest.BuiltUtc, accepted.SyncedUtc);
        Assert.Empty(Store().ReadSentOrderStatuses(snapshot.Locations[1].Id));
        Assert.Null(Store().ReadSentOrderStatus(Guid.NewGuid()));
    }

    [Fact]
    public async Task Should_HaveNoSentStatuses_When_TheSnapshotIs16()
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 2, products: 3, version: "1.6");

        await tablet.SyncAsync(snapshot);

        Assert.Empty(Store().ReadSentOrderStatuses(snapshot.Locations[0].Id));
    }

    [Theory]
    [InlineData("count wrong")]
    [InlineData("unknown status")]
    [InlineData("reason on a pending order")]
    [InlineData("reason too long")]
    [InlineData("despatch of a pending order")]
    [InlineData("despatch of an unknown order")]
    [InlineData("unknown shop")]
    [InlineData("repeated despatch")]
    [InlineData("family missing")]
    [InlineData("statuses on 1.6")]
    public async Task Should_RefuseTheSnapshot_When_ASentStatusIsMalformed(string fault)
    {
        ActiveSnapshot before = await tablet.SyncAsync(Snapshots.Build("colm", locations: 2, products: 3, version: "1.6"));
        JsonObject json = JsonSerializer.SerializeToNode(WithStatuses(), SnapshotContract.JsonOptions)!.AsObject();
        JsonArray sent = json["sentOrders"]!.AsArray(), despatches = json["orderDespatches"]!.AsArray();
        JsonNode counts = json["manifest"]!["counts"]!;
        string version = SnapshotContract.CurrentVersion;
        switch (fault)
        {
            case "count wrong": counts["sentOrders"] = 2; break;
            case "unknown status": sent[0]!["status"] = "Shipped"; break;
            case "reason on a pending order": sent[0]!["rejectionReason"] = "Account on hold"; break;
            case "reason too long": sent[1]!["rejectionReason"] = new string('x', 201); break;
            case "despatch of a pending order": despatches[0]!["orderId"] = Pending.ToString(); break;
            case "despatch of an unknown order": despatches[0]!["orderId"] = Guid.NewGuid().ToString(); break;
            case "unknown shop": sent[0]!["locationId"] = Guid.NewGuid().ToString(); break;
            case "repeated despatch": despatches.Add(despatches[0]!.DeepClone()); counts["orderDespatches"] = 3; break;
            case "family missing": json.Remove("orderDespatches"); counts["orderDespatches"] = 0; break;
            case "statuses on 1.6": version = "1.6"; json["manifest"]!["version"] = version; break;
        }
        tablet.Server.Serve(EncodedSnapshot.FromJson(Encoding.UTF8.GetBytes(json.ToJsonString()), version));

        SyncOutcome outcome = await tablet.Sync().SyncAsync();

        Assert.Equal(SyncStatus.Failed, outcome.Status);
        Assert.Equal(before.Generation, Store().ReadActive()!.Generation);
    }
}
