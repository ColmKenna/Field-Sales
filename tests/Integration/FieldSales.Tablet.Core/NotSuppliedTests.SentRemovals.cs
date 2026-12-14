using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core.Tests;

public sealed partial class NotSuppliedTests
{
    [Fact] // WI-082 S4–S6, S8
    public async Task Should_RecordTheOrderAsTold_When_TheRepTapsToldThem()
    {
        await tablet.SyncAsync(Removals());
        NotSuppliedOrders orders = NotSupplied();
        TabletTold told = orders.Tell(QuinnsOrder)!;

        Assert.Equal(2, orders.ForSentOrder(QuinnsOrder).Count);
        Assert.All(orders.ForSentOrder(QuinnsOrder).Values,
            line => Assert.Equal(NotSuppliedOrders.ToldText(told, tablet.Clock), line.Told));
        Assert.Equal([Unsent(), Count(1)], Counters());
        Assert.True(orders.Undo(told));
        Assert.All(orders.ForSentOrder(QuinnsOrder).Values, line => Assert.Null(line.Told));
        Assert.Equal([Unsent(), Count(2)], Counters());
    }

    [Fact] // WI-082 S9, S10
    public async Task Should_KeepTheSyncedToldTime_When_OnlyTheLaterRemovalNeedsTelling()
    {
        await tablet.SyncAsync(Day(Removed(QuinnsOrder, Spf30, "SPF30", told: RemovedAt.AddMinutes(20)),
            Removed(QuinnsOrder, NappyWipes, "Wipes", "retired")));
        NotSuppliedOrders orders = NotSupplied();
        var lines = orders.ForSentOrder(QuinnsOrder);
        Assert.NotNull(lines[Spf30].Told);
        Assert.Equal(new SentRemoval("retired", null), lines[NappyWipes]);

        Assert.Equal([NappyWipes], orders.Tell(QuinnsOrder)!.LineIds);
        Assert.Equal(lines[Spf30], orders.ForSentOrder(QuinnsOrder)[Spf30]);
    }
}
