using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>Unsent format 6: each sent Call and order is keyed by its shop and day, so Home and the shop screens read only the
/// sent work they show. An item Home can't read has no key, and every keyed read still includes it.</summary>
[Trait("Category", "Integration")]
public sealed class SentKeysTests : IDisposable
{
    private readonly TestTablet tablet = new();
    private TabletSnapshot snapshot = null!;

    public void Dispose() => tablet.Dispose();

    private UnsentStore Unsent() => new(tablet.Workspace());

    private async Task<(TabletCall Call, TabletOrder Order, TabletOrder Elsewhere, Guid Legacy)> SendWorkAsync()
    {
        snapshot = Snapshots.Build("colm", locations: 2, products: 1, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(snapshot);
        Guid callId = Guid.NewGuid();
        Assert.True(new CallStore(tablet.Workspace(), tablet.Clock).Save(callId, snapshot.Locations[0].Id,
            new(CallChannel.InPerson, "Pitched the autumn range")).Succeeded);
        OrderStore orders = new(tablet.Workspace(), tablet.Clock);
        TabletOrder order = orders.AddLine(Guid.NewGuid(), snapshot.Locations[0].Id, snapshot.Products[0].Id, 36m).Order!;
        TabletOrder elsewhere = orders.AddLine(Guid.NewGuid(), snapshot.Locations[1].Id, snapshot.Products[0].Id, 36m).Order!;
        Guid legacy = Guid.NewGuid();
        Unsent().Save(new(legacy, UnsentKind.Call, tablet.Clock.GetUtcNow(), """{"old":"work"}"""));
        foreach (Guid id in new[] { callId, order.Id, elsewhere.Id, legacy }) Assert.True(Unsent().MarkSent(id, tablet.Clock.GetUtcNow()));
        return (CallStore.Parse(Unsent().FindSent(callId)!.Item)!, order, elsewhere, legacy);
    }

    private Dictionary<Guid, (string? LocationId, string? WorkDate)> Keys()
    {
        using SqliteConnection connection = SqliteEngine.Open(tablet.Workspace().UnsentPath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, location_id, work_date FROM sent";
        using SqliteDataReader reader = command.ExecuteReader();
        Dictionary<Guid, (string?, string?)> keys = [];
        while (reader.Read())
            keys[Guid.Parse(reader.GetString(0))] = (reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
        return keys;
    }

    private static (string?, string?) Key(Guid location, DateOnly day) => (location.ToString(), day.ToString("yyyy-MM-dd"));

    private (IReadOnlyList<RecentItem> Recent, int HomeOrders, int HomeCalls, bool Unreadable) Screens()
    {
        HomeDayRecord home = new HomeRecordReader(tablet.Workspace(), tablet.Clock).Read();
        IEnumerable<HomeDayLocation> rows = home.Sections.SelectMany(section => section.Locations);
        return (RecentSentWork.Read(tablet.Workspace(), snapshot.Locations[0].Id, tablet.Clock),
            rows.Sum(row => row.Orders.Count), rows.Sum(row => row.Calls.Count), home.HasUnreadableActivity);
    }

    [Fact]
    public async Task Should_KeyEachSentItemByItsShopAndDay_When_ItIsMarkedSent()
    {
        var (call, order, elsewhere, legacy) = await SendWorkAsync();

        Assert.Equal(new Dictionary<Guid, (string?, string?)>
        {
            [call.Id] = Key(call.LocationId, call.CalledOn),
            [order.Id] = Key(order.LocationId, order.TakenOn),
            [elsewhere.Id] = Key(elsewhere.LocationId, elsewhere.TakenOn),
            [legacy] = (null, null) // Home can't read it, so every keyed read includes it.
        }, Keys());
        Assert.Equal([call.Id, order.Id, legacy], Unsent().ReadSent(snapshot.Locations[0].Id).Select(item => item.Item.Id)
            .OrderBy(id => id == legacy).ThenBy(id => id == order.Id));
    }

    [Fact]
    public async Task Should_ReadOnlyTheDaysAndUnkeyedSentWork_When_HomeIsRead()
    {
        var (_, order, elsewhere, _) = await SendWorkAsync();

        var today = Screens();
        Assert.Equal((2, 1, true), (today.HomeOrders, today.HomeCalls, today.Unreadable)); // The legacy item still counts as unreadable.
        Assert.Equal([order.Id], today.Recent.Where(item => item.Kind == UnsentKind.Order).Select(item => item.Id));
        Assert.DoesNotContain(today.Recent, item => item.Id == elsewhere.Id);

        tablet.Clock.Advance(TimeSpan.FromDays(1));
        var tomorrow = Screens();
        Assert.Equal((0, 0, true), (tomorrow.HomeOrders, tomorrow.HomeCalls, tomorrow.Unreadable));
        Assert.Equal(today.Recent, tomorrow.Recent);
    }

    [Fact]
    public async Task Should_KeyTheSentHistoryAndShowTheSameScreens_When_AFormat5DatabaseIsUpgraded()
    {
        await SendWorkAsync();
        Dictionary<Guid, (string?, string?)> keyed = Keys();
        var before = Screens();
        using (SqliteConnection connection = SqliteEngine.Open(tablet.Workspace().UnsentPath))
            SqliteEngine.Execute(connection, UnsentFormats.DropToldIndexes + UnsentFormats.DropSentKeys + "PRAGMA user_version=5;");

        var after = Screens();

        Assert.Equal(before.Recent, after.Recent);
        Assert.Equal((before.HomeOrders, before.HomeCalls, before.Unreadable), (after.HomeOrders, after.HomeCalls, after.Unreadable));
        Assert.Equal(keyed, Keys());
        using SqliteConnection check = SqliteEngine.Open(tablet.Workspace().UnsentPath);
        using SqliteCommand version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.Equal(7L, (long)version.ExecuteScalar()!);
    }
}
