using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-081: Told them and Undo on the Not supplied list (S12, S13), a later removal (S15), and viewing an order (S16).</summary>
public sealed partial class NotSuppliedTests
{
    [Fact] // Scenario 4 (S12)
    public async Task Should_RecordEveryUntoldLineAsToldAndStopCounting_When_ToldThemIsTapped()
    {
        TabletSnapshot day = Removals();
        await tablet.SyncAsync(day);

        TabletTold told = NotSupplied().Tell(QuinnsOrder)!;

        Assert.Equal((ToldKind.Told, "colm", QuinnsOrder, day.Locations[0].Id, tablet.Clock.GetUtcNow(), (Guid?)null),
            (told.Kind, told.CapturingRep, told.OrderId, told.LocationId, told.RecordedUtc, told.CallId));
        Assert.Equal([Spf30, NappyWipes], told.LineIds);
        StoredTold stored = Assert.Single(new UnsentStore(tablet.Workspace()).ReadTold());
        Assert.Equal((told.Id, (DateTimeOffset?)null), (stored.Record.Id, stored.SentUtc));
        // The told record is not captured work, so Unsent stays at 0 (D4).
        Assert.Equal([Unsent(), Count(1)], Counters());
        Assert.Equal([CareysOrder], NotSupplied().Read().Select(order => order.OrderId));
    }

    [Fact] // Scenario 6 (S13), before the told record has uploaded
    public async Task Should_CountAgain_When_UndoIsTappedBeforeUpload()
    {
        await tablet.SyncAsync(Removals());
        TabletTold told = NotSupplied().Tell(QuinnsOrder)!;

        Assert.True(NotSupplied().Undo(told));

        // Nothing was sent, so nothing is left to send: the told record is simply gone.
        Assert.Empty(new UnsentStore(tablet.Workspace()).ReadTold());
        Assert.Equal([Unsent(), Count(2)], Counters());
        Assert.False(NotSupplied().Undo(told));
    }

    [Fact] // Scenario 9 (S15, EC-NEW-007)
    public async Task Should_CountAgainWithOnlyTheNewLine_When_ALaterRemovalReachesAToldOrder()
    {
        await tablet.SyncAsync(Day(Removed(QuinnsOrder, Spf30, "SPF30 Sun Lotion 200ml")));
        NotSupplied().Tell(QuinnsOrder);
        Assert.Equal([Unsent()], Counters());

        await tablet.SyncAsync(Day(Removed(QuinnsOrder, Spf30, "SPF30 Sun Lotion 200ml"),
            Removed(QuinnsOrder, NappyWipes, "Nappy Wipes 64pk", "no longer in an active range")));

        Assert.Equal([Unsent(), Count(1)], Counters());
        NotSuppliedOrder quinns = Assert.Single(NotSupplied().Read());
        Assert.Equal([new NotSuppliedLine(NappyWipes, "Nappy Wipes 64pk", "no longer in an active range")], quinns.Lines);
        // Telling them again covers only the new line; the first keeps its own told record.
        Assert.Equal([NappyWipes], NotSupplied().Tell(QuinnsOrder)!.LineIds);
    }

    [Fact] // Scenario 10 (S16)
    public async Task Should_StillCount_When_TheRemovedLinesAreOnlyViewed()
    {
        TabletSnapshot day = Removals();
        await tablet.SyncAsync(day);
        Assert.True(new OrderStore(tablet.Workspace(), tablet.Clock).AddLine(QuinnsOrder, day.Locations[0].Id, day.Products[0].Id, 6m).Succeeded);
        Assert.True(new UnsentStore(tablet.Workspace()).MarkSent(QuinnsOrder, tablet.Clock.GetUtcNow()));
        NotSuppliedOrder listed = NotSupplied().Read().Single(order => order.OrderId == QuinnsOrder);
        Assert.Equal($"/locations/{day.Locations[0].Id}/orders/{QuinnsOrder}", listed.Href);

        // Opening the order from the list reads what T-08 reads, and records nothing.
        Assert.NotNull(new OrderStore(tablet.Workspace(), tablet.Clock).Read(QuinnsOrder));
        Assert.NotNull(new SnapshotStore(tablet.Workspace(), tablet.Clock).ReadSentOrderStatus(QuinnsOrder));

        Assert.Equal([Unsent(), Count(2)], Counters());
        Assert.Empty(new UnsentStore(tablet.Workspace()).ReadTold());
    }
}
