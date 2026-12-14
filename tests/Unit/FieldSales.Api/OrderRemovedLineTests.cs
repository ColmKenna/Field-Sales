using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using static FieldSales.Catalogue.Contracts.ProductAvailabilityState;

namespace FieldSales.Api.Tests;

/// <summary>WI-080 (T-8.4.1) D1 and D5: which captured lines are removed at acceptance, and what is recorded for one.</summary>
[Trait("Category", "Unit")]
public sealed class OrderRemovedLineTests
{
    private static readonly DateTimeOffset CutOff = new(2026, 12, 10, 16, 0, 0, TimeSpan.Zero);

    public static TheoryData<ProductAvailabilityFacts, NotOrderableReason?> Cases => new()
    {
        { new(Unavailable), NotOrderableReason.Retired },
        { new(Active, Ranges: RangeStanding.EveryRangeArchived), NotOrderableReason.NoActiveRange },
        { new(TemporarilyUnavailable, new DateOnly(2026, 12, 20)), null },
        { new(TemporarilyUnavailable), null },
        { new(RunOut, RunOutRemaining: 0), null },
        { new(RunOut, RunOutRemaining: 4), null },
        { new(Discontinuing), null },
        { new(Active), null }
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Should_RemoveOnlyALineWhoseProductIsGoneForGood_When_TheOrderIsAccepted(ProductAvailabilityFacts facts, NotOrderableReason? reason) =>
        Assert.Equal(reason, OrderRemovedLine.ReasonToRemove(facts));

    [Fact]
    public void Should_RecordTheReasonInWordsAndNotYetTold_When_ALineIsRemoved()
    {
        Guid order = Guid.NewGuid();
        OrderLine line = Line();

        OrderRemovedLine retired = OrderRemovedLine.Of(order, line, NotOrderableReason.Retired, CutOff.ToOffset(TimeSpan.FromHours(1)));
        OrderRemovedLine unranged = OrderRemovedLine.Of(order, line, NotOrderableReason.NoActiveRange, CutOff);

        Assert.Equal((order, line.Id, line.ProductId, NotOrderableReason.Retired, "no longer available", CutOff, TimeSpan.Zero, (DateTimeOffset?)null),
            (retired.OrderId, retired.LineId, retired.ProductId, retired.Reason, retired.ReasonText, retired.RemovedUtc, retired.RemovedUtc.Offset,
                retired.ToldUtc));
        Assert.Equal("no longer in an active range", unranged.ReasonText);
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderRemovedLine.Of(order, line, NotOrderableReason.TemporarilyUnavailable, CutOff));
    }

    [Fact] // D10
    public void Should_KeepEveryLineButTheRemovedOnesInCapturedOrder_When_WorkingOutWhatIsStillToSupply()
    {
        OrderLine[] captured = [Line(), Line(), Line()];

        Assert.Equal([captured[0], captured[2]], OrderRemovedLine.Supplied(captured, new HashSet<Guid> { captured[1].Id }));
        Assert.Same(captured, OrderRemovedLine.Supplied(captured, new HashSet<Guid>()));
        Assert.Empty(OrderRemovedLine.Supplied(captured, captured.Select(line => line.Id).ToHashSet()));
    }

    [Fact] // D7
    public void Should_SayHowManyLinesWereRemovedAndWhoWasPrompted_When_WritingTheNote()
    {
        Assert.Equal("1 line could not be supplied and was removed — Colm Kenna prompted to tell the customer",
            OrderRemovedLine.Note(1, "Colm Kenna"));
        Assert.Equal("2 lines could not be supplied and were removed — Colm Kenna prompted to tell the customer",
            OrderRemovedLine.Note(2, "Colm Kenna"));
    }

    [Fact] // WI-081 D5
    public void Should_KeepTheFirstToldTimeAndClearOnlyItsOwn_When_ToldAndTakenBack()
    {
        OrderRemovedLine line = OrderRemovedLine.Of(Guid.NewGuid(), Line(), NotOrderableReason.Retired, CutOff);
        DateTimeOffset tapped = CutOff.AddHours(20).ToOffset(TimeSpan.FromHours(1)), called = tapped.AddHours(1);

        line.Tell(tapped);
        line.Tell(called);
        Assert.Equal((tapped, TimeSpan.Zero), (line.ToldUtc!.Value, line.ToldUtc.Value.Offset));

        line.Untell(called); // The Call's record told nothing here, so taking it back leaves the tap.
        Assert.Equal(tapped, line.ToldUtc);
        line.Untell(tapped);
        Assert.Null(line.ToldUtc);
    }

    private static OrderLine Line() => new(Guid.NewGuid(), Guid.NewGuid(), "SUN-30", "SPF30 Sun Lotion 200ml", 12m, "Each",
        new OrderLinePrice(8.95m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, []), new OrderSnapshotRef("1.2", CutOff));
}
