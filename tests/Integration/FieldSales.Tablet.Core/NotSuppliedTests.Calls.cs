using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-081: logging a Call at a shop tells it about every line still untold there (S14).</summary>
public sealed partial class NotSuppliedTests
{
    private static readonly Guid QuinnsSecondOrder = new("7a1f2b30-0000-0000-0000-000000000083");
    private static readonly Guid Shampoo = new("8b2e3c40-0000-0000-0000-000000000084");

    // Removals(), plus a second order at Quinn's taken Wed 23 Sep with Shampoo removed.
    private static TabletSnapshot TwoOrdersAtQuinns()
    {
        TabletSnapshot day = Removals();
        return day with
        {
            SentOrders = [.. day.SentOrders!,
                new(QuinnsSecondOrder, day.Locations[0].Id, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 23))],
            RemovedLines = [.. day.RemovedLines!, Removed(QuinnsSecondOrder, Shampoo, "Shampoo 400ml")],
            Manifest = day.Manifest with { Counts = day.Manifest.Counts with { SentOrders = 3, RemovedLines = 4 } }
        };
    }

    private CallStore Calls() => new(tablet.Workspace(), tablet.Clock);

    [Theory] // Scenario 7 (S14)
    [InlineData(CallChannel.InPerson)]
    [InlineData(CallChannel.Phone)]
    public async Task Should_RecordTheShopsUntoldLinesAsTold_When_ACallIsLoggedThere(CallChannel channel)
    {
        TabletSnapshot day = TwoOrdersAtQuinns();
        await tablet.SyncAsync(day);
        Guid callId = Guid.NewGuid();

        CallResult call = Calls().Save(callId, day.Locations[0].Id, new(channel, "Talked through the autumn range"));

        Assert.True(call.Succeeded, call.Error);
        // One told record per order at the shop, each naming the Call and recorded when it was saved.
        IReadOnlyList<StoredTold> told = new UnsentStore(tablet.Workspace()).ReadTold();
        Assert.Equal([QuinnsOrder, QuinnsSecondOrder], told.Select(row => row.Record.OrderId));
        Assert.Equal([[Spf30, NappyWipes], [Shampoo]], told.Select(row => row.Record.LineIds.ToArray()));
        Assert.All(told, row => Assert.Equal((ToldKind.Told, (Guid?)callId, tablet.Clock.GetUtcNow(), day.Locations[0].Id, (DateTimeOffset?)null),
            (row.Record.Kind, row.Record.CallId, row.Record.RecordedUtc, row.Record.LocationId, row.SentUtc)));
        Assert.Equal([CareysOrder], NotSupplied().Read().Select(order => order.OrderId));
        Assert.Equal([Unsent(1), Count(1)], Counters());
    }

    [Fact] // Scenario 8 (S14)
    public async Task Should_LeaveOtherShopsCounting_When_ACallIsLoggedElsewhere()
    {
        TabletSnapshot day = Removals();
        await tablet.SyncAsync(day);

        Assert.True(Calls().Save(Guid.NewGuid(), day.Locations[2].Id, new(CallChannel.InPerson, "No orders here")).Succeeded);

        Assert.Empty(new UnsentStore(tablet.Workspace()).ReadTold());
        Assert.Equal([CareysOrder, QuinnsOrder], NotSupplied().Read().Select(order => order.OrderId));
        Assert.Equal([Unsent(1), Count(2)], Counters());
    }

    [Fact]
    public async Task Should_KeepTheCallsToldRecords_When_TheCallIsCorrected()
    {
        TabletSnapshot day = Removals();
        await tablet.SyncAsync(day);
        Guid callId = Guid.NewGuid();
        Assert.True(Calls().Save(callId, day.Locations[0].Id, new(CallChannel.InPerson, "Talked through the autumn range")).Succeeded);

        Assert.True(Calls().Correct(callId, day.Locations[0].Id, new(CallChannel.Phone, "Talked through the autumn range")).Succeeded);

        StoredTold told = Assert.Single(new UnsentStore(tablet.Workspace()).ReadTold());
        Assert.Equal((QuinnsOrder, (Guid?)callId), (told.Record.OrderId, told.Record.CallId));
        Assert.Equal([Unsent(1), Count(1)], Counters());
    }

    [Fact]
    public async Task Should_RecordNothingMore_When_TheShopWasAlreadyTold()
    {
        TabletSnapshot day = Removals();
        await tablet.SyncAsync(day);
        TabletTold tapped = NotSupplied().Tell(QuinnsOrder)!;

        Assert.True(Calls().Save(Guid.NewGuid(), day.Locations[0].Id, new(CallChannel.InPerson, "Talked through the autumn range")).Succeeded);

        Assert.Equal([tapped.Id], new UnsentStore(tablet.Workspace()).ReadTold().Select(row => row.Record.Id));
    }
}
