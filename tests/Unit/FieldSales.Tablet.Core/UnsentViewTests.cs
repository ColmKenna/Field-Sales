using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Unit")]
public sealed class UnsentViewTests
{
    private static readonly DateTimeOffset SavedAt = new(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);
    private static readonly OrderSnapshotRef Snapshot = new("1.0", SavedAt);

    private static TabletOrder OrderIn(OrderState state) => new(
        OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), state,
        Guid.NewGuid(), Guid.NewGuid(), "colm", new DateOnly(2026, 10, 31), null, Snapshot, []);

    [Theory]
    [InlineData(OrderState.ReadyToSend, UnsentSection.ReadyToSend)]
    [InlineData(OrderState.InProgress, UnsentSection.InProgress)]
    public void Should_DeriveSectionFromOrderStateWithoutParsingJson_When_OrderIsPresent(OrderState state, UnsentSection expected)
    {
        TabletOrder order = OrderIn(state);
        // Non-JSON payload proves Section derives from Order.State rather than calling JsonDocument.Parse.
        UnsentItem item = new(order.Id, UnsentKind.Order, SavedAt, "not-json");
        UnsentView view = new(item, "Byrne's Chemist", order, null);

        Assert.Equal(expected, view.Section);
    }

    [Theory]
    [InlineData("""{"state":"ReadyToSend"}""", UnsentSection.ReadyToSend)]
    [InlineData("""{"state":"InProgress"}""", UnsentSection.InProgress)]
    [InlineData("""{"state":"Unknown"}""", UnsentSection.Other)]
    [InlineData("""{"state":42}""", UnsentSection.Other)]
    [InlineData("""{}""", UnsentSection.Other)]
    public void Should_FallBackToJsonState_When_OrderIsNullOnMalformedOrderRecord(string json, UnsentSection expected)
    {
        UnsentItem item = new(Guid.NewGuid(), UnsentKind.Order, SavedAt, json);
        UnsentView view = new(item, "Byrne's Chemist", null, null);

        Assert.Equal(expected, view.Section);
    }

    [Fact]
    public void Should_ClassifyCallAsReadyToSend_When_NotRejected()
    {
        UnsentItem item = new(Guid.NewGuid(), UnsentKind.Call, SavedAt, """{"channel":"InPerson"}""");
        UnsentView view = new(item, "Byrne's Chemist", null, "In person");

        Assert.Equal(UnsentSection.ReadyToSend, view.Section);
    }

    [Theory]
    [InlineData(UnsentKind.Order)]
    [InlineData(UnsentKind.Call)]
    [InlineData(UnsentKind.ScheduleChange)]
    public void Should_ClassifyRejectedItemAsNeedsAttention_RegardlessOfKind(UnsentKind kind)
    {
        TabletOrder? order = kind == UnsentKind.Order ? OrderIn(OrderState.ReadyToSend) : null;
        UnsentItem item = new(Guid.NewGuid(), kind, SavedAt, """{"state":"ReadyToSend"}""")
        {
            Rejection = new("incomplete", "Rejected", 400, SavedAt)
        };
        UnsentView view = new(item, "Byrne's Chemist", order, null);

        Assert.Equal(UnsentSection.NeedsAttention, view.Section);
    }

    [Fact]
    public void Should_ClassifyUnknownOrOtherKindsAsOther_When_NotRejected()
    {
        UnsentItem scheduleChange = new(Guid.NewGuid(), UnsentKind.ScheduleChange, SavedAt, "{}");
        UnsentItem unknown = new(Guid.NewGuid(), (UnsentKind)999, SavedAt, "{}");

        Assert.Equal(UnsentSection.Other, new UnsentView(scheduleChange, "Byrne's Chemist", null, null).Section);
        Assert.Equal(UnsentSection.Other, new UnsentView(unknown, "Byrne's Chemist", null, null).Section);
    }

    [Fact]
    public void Should_RecomputeSection_When_WithExpressionReplacesItemOrOrder()
    {
        TabletOrder readyOrder = OrderIn(OrderState.ReadyToSend);
        UnsentItem readyItem = new(readyOrder.Id, UnsentKind.Order, SavedAt, """{"state":"ReadyToSend"}""");
        UnsentView ready = new(readyItem, "Byrne's Chemist", readyOrder, null);
        Assert.Equal(UnsentSection.ReadyToSend, ready.Section);

        UnsentView rejected = ready with
        {
            Item = readyItem with { Rejection = new("incomplete", "Rejected", 400, SavedAt) }
        };
        UnsentView inProgress = ready with
        {
            Order = readyOrder with { State = OrderState.InProgress }
        };

        Assert.Equal(UnsentSection.NeedsAttention, rejected.Section);
        Assert.Equal(UnsentSection.InProgress, inProgress.Section);
    }
}
