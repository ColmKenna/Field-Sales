using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Tests;

// WI-072 (T-7.3.1): what the warehouse sent against an order's lines, and what is outstanding, at the rule level. The stored
// behaviour, append-only history and the race are covered by OrderDespatchTests.
[Trait("Category", "Unit")]
public sealed class OrderDespatchRulesTests
{
    private static readonly Guid OrderId = Guid.NewGuid();
    private static readonly DateOnly AcceptedOn = new(2026, 10, 9);
    private static readonly DateOnly Oct12 = new(2026, 10, 12);
    private static readonly DateOnly Oct19 = new(2026, 10, 19);
    private static readonly DateTimeOffset Recorded = new(2026, 10, 19, 9, 0, 0, TimeSpan.Zero);

    private static readonly OrderLine Spf30 = Line("SPF30", 36);
    private static readonly OrderLine Aftersun = Line("AFTERSUN", 12);

    [Fact]
    public void Should_LeaveOutstandingAsOrderedLessAllSent_When_DespatchesAccumulate()
    {
        OrderDespatch first = Record(0, Oct12, (Spf30.Id, 24), (Aftersun.Id, 12));
        OrderDespatch second = Record(1, Oct19, (Spf30.Id, 12));

        OrderFulfilment none = OrderFulfilment.From([Spf30, Aftersun], []);
        OrderFulfilment partly = OrderFulfilment.From([Spf30, Aftersun], [first]);
        OrderFulfilment all = OrderFulfilment.From([Spf30, Aftersun], [second, first]);

        Assert.Equal([36m, 12m], none.Lines.Select(line => line.Outstanding));
        Assert.Equal([12m, 0m], partly.Lines.Select(line => line.Outstanding));
        Assert.Equal([0m, 0m], all.Lines.Select(line => line.Outstanding));
        // History in date order, whatever order the despatches were read in.
        Assert.Equal([new SentQuantity(Oct12, 24), new SentQuantity(Oct19, 12)], all.Lines[0].Sent);
        Assert.Equal((2, 1, 2), (first.Lines.Count, second.Number - first.Number, second.Number));
    }

    [Fact]
    public void Should_ReadNotSentPartlySentOrAllSent_When_LinesAreUnsentMixedOrComplete()
    {
        OrderFulfilment none = OrderFulfilment.From([Spf30, Aftersun], []);
        OrderFulfilment partly = OrderFulfilment.From([Spf30, Aftersun], [Record(0, Oct12, (Aftersun.Id, 12))]);
        OrderFulfilment all = OrderFulfilment.From([Spf30, Aftersun], [Record(0, Oct12, (Spf30.Id, 36), (Aftersun.Id, 12))]);

        Assert.Equal((OrderFulfilmentState.NotSent, OrderFulfilmentState.PartlySent, OrderFulfilmentState.AllSent),
            (none.State, partly.State, all.State));
        Assert.Equal((OrderViewContract.NotSent, OrderViewContract.PartlySent, OrderViewContract.AllSent),
            (none.StateName, partly.StateName, all.StateName));
        Assert.Equal((true, true, false), (none.AnythingOutstanding, partly.AnythingOutstanding, all.AnythingOutstanding));
    }

    [Fact] // WI-080 D2: every line was removed at acceptance
    public void Should_ReadNotSentWithNothingOutstanding_When_NoLineIsLeftToSupply()
    {
        OrderFulfilment nothing = OrderFulfilment.From([], []);

        Assert.Equal((OrderFulfilmentState.NotSent, OrderViewContract.NotSent, false),
            (nothing.State, nothing.StateName, nothing.AnythingOutstanding));
    }

    [Fact] // S4
    public void Should_RefuseWithOnlyNOutstanding_When_AQuantityExceedsTheLinesOutstanding()
    {
        OrderFulfilment fulfilment = OrderFulfilment.From([Spf30, Aftersun], []);

        var problems = fulfilment.Problems(Entry(Oct12, (Spf30.Id, 40), (Aftersun.Id, 12)), AcceptedOn, Oct19);

        Assert.Equal("Only 36 outstanding", Assert.Single(problems, problem => problem.Key == Spf30.Id.ToString()).Value);
        Assert.Single(problems);
    }

    [Fact]
    public void Should_AcceptAPartQuantity_When_TheLineIsMeasureBased()
    {
        OrderLine cheese = Line("CHEDDAR", 4, "kg");
        OrderFulfilment fulfilment = OrderFulfilment.From([cheese], [Record(0, Oct12, (cheese.Id, 2.5m))]);

        Assert.Equal(1.5m, fulfilment.Lines[0].Outstanding);
        Assert.Empty(fulfilment.Problems(Entry(Oct19, (cheese.Id, 1.5m)), AcceptedOn, Oct19));
        Assert.Equal("Only 1.5 outstanding", fulfilment.Problems(Entry(Oct19, (cheese.Id, 2m)), AcceptedOn, Oct19)[cheese.Id.ToString()]);
        Assert.Equal("Use at most 3 decimal places.",
            fulfilment.Problems(Entry(Oct19, (cheese.Id, 1.2345m)), AcceptedOn, Oct19)[cheese.Id.ToString()]);
    }

    [Fact] // Q7: the whole outstanding quantity is always allowed, however it was captured
    public void Should_AllowTheWholeOutstanding_When_ItHasMoreThanThreeDecimalPlaces()
    {
        OrderLine odd = Line("ODD", 1.2345m, "kg");

        Assert.Empty(OrderFulfilment.From([odd], []).Problems(Entry(Oct19, (odd.Id, 1.2345m)), AcceptedOn, Oct19));
    }

    [Fact]
    public void Should_LeaveALineOut_When_ItsSendingNowIsZero()
    {
        OrderFulfilment fulfilment = OrderFulfilment.From([Spf30, Aftersun], []);
        DespatchEntry entry = Entry(Oct12, (Spf30.Id, 24), (Aftersun.Id, 0));

        Assert.Empty(fulfilment.Problems(entry, AcceptedOn, Oct19));
        OrderDespatch despatch = OrderFulfilment.Despatch(OrderId, 0, entry, Recorded, OrderDespatchSource.HeadOffice, "niamh");
        Assert.Equal([Spf30.Id], despatch.Lines.Select(line => line.LineId));
    }

    [Fact]
    public void Should_RefuseTheDespatch_When_EveryLineIsZero()
    {
        OrderFulfilment fulfilment = OrderFulfilment.From([Spf30, Aftersun], []);

        Assert.Equal("Enter a quantity for at least one line.",
            fulfilment.Problems(Entry(Oct12, (Spf30.Id, 0), (Aftersun.Id, 0)), AcceptedOn, Oct19)[OrderFulfilment.LinesField]);
        Assert.Equal("Enter a quantity for at least one line.",
            fulfilment.Problems(Entry(Oct12), AcceptedOn, Oct19)[OrderFulfilment.LinesField]);
    }

    [Fact]
    public void Should_RefuseTheQuantity_When_ItIsNegativeOrNamesAnUnknownLine()
    {
        OrderFulfilment fulfilment = OrderFulfilment.From([Spf30, Aftersun], []);

        var negative = fulfilment.Problems(Entry(Oct12, (Spf30.Id, -1), (Aftersun.Id, 12)), AcceptedOn, Oct19);
        var unknown = fulfilment.Problems(Entry(Oct12, (Guid.NewGuid(), 1), (Aftersun.Id, 12)), AcceptedOn, Oct19);
        var twice = fulfilment.Problems(Entry(Oct12, (Aftersun.Id, 6), (Aftersun.Id, 6)), AcceptedOn, Oct19);

        Assert.Equal("Can't be less than 0.", negative[Spf30.Id.ToString()]);
        Assert.Equal("A line isn't on this order.", unknown[OrderFulfilment.LinesField]);
        Assert.Equal("A line is named twice.", twice[OrderFulfilment.LinesField]);
    }

    [Fact] // Q3
    public void Should_AllowAPastDate_When_ItIsOnOrAfterTheAcceptanceDay()
    {
        OrderFulfilment fulfilment = OrderFulfilment.From([Spf30], []);

        Assert.Empty(fulfilment.Problems(Entry(AcceptedOn, (Spf30.Id, 36)), AcceptedOn, Oct19));
        Assert.Empty(fulfilment.Problems(Entry(Oct12, (Spf30.Id, 36)), AcceptedOn, Oct19));
        Assert.Equal("The despatch date can't be in the future.",
            fulfilment.Problems(Entry(Oct19.AddDays(1), (Spf30.Id, 36)), AcceptedOn, Oct19)[OrderFulfilment.DateField]);
        Assert.Equal("The despatch date can't be before the order was accepted on 9 Oct 2026.",
            fulfilment.Problems(Entry(AcceptedOn.AddDays(-1), (Spf30.Id, 36)), AcceptedOn, Oct19)[OrderFulfilment.DateField]);
    }

    [Fact]
    public void Should_RefuseEveryDespatch_When_TwoCapturedLinesShareAnId()
    {
        OrderLine twin = Spf30 with { ProductCode = "TWIN" };
        OrderFulfilment fulfilment = OrderFulfilment.From([Spf30, twin], []);

        Assert.False(fulfilment.HasDistinctLines);
        Assert.Contains(OrderFulfilment.LinesField, fulfilment.Problems(Entry(Oct12, (Spf30.Id, 1)), AcceptedOn, Oct19).Keys);
    }

    private static OrderDespatch Record(int last, DateOnly on, params (Guid LineId, decimal Quantity)[] lines) =>
        OrderFulfilment.Despatch(OrderId, last, Entry(on, lines), Recorded, OrderDespatchSource.HeadOffice, "niamh");

    private static DespatchEntry Entry(DateOnly on, params (Guid LineId, decimal Quantity)[] lines) => new(on, lines);

    private static OrderLine Line(string code, decimal quantity, string unit = "Each")
    {
        OrderSnapshotRef snapshot = new("1.2", new DateTimeOffset(2026, 10, 1, 6, 42, 0, TimeSpan.Zero));
        return new OrderLine(Guid.NewGuid(), Guid.NewGuid(), code, code, quantity, unit,
            new OrderLinePrice(8.95m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, []), snapshot);
    }
}
