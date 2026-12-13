using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Tests;

// WI-070 (T-7.2.1): head office holds, rejects and releases orders by hand before the cut-off (H2.9). Agreed scenarios H2, H3,
// R2, R3 and L2 at the rule level; the stored behaviour and the race are covered by OrderDecisionTests.
[Trait("Category", "Unit")]
public sealed class OrderDecisionRulesTests
{
    private static readonly DateTimeOffset Received = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TwoPm = new(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CutOff = new(2026, 12, 10, 16, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, "is required.")]
    [InlineData("", "is required.")]
    [InlineData("  ", "is required.")]
    [InlineData("  Hold  ", null)]
    [InlineData("Holds", "must be at most 4 characters.")]
    [InlineData("A\tB", "can't contain control characters.")]
    [InlineData("A\r\nB", null)]
    public void Should_ReportTheDecisionTextProblem_AfterTrimming(string? text, string? expected)
    {
        Assert.Equal(expected, ReceivedOrder.TextProblem(text, 4));
    }

    [Fact] // H1 at the rule level
    public void Should_HoldWithItsTrimmedNoteWhoAndWhen_When_APendingOrderIsHeld()
    {
        ReceivedOrder order = Pending();

        order.Hold("  Credit stop - check with accounts ", "niamh", TwoPm.ToOffset(TimeSpan.FromHours(1)));

        Assert.Equal((OrderLifecycleStatus.Held, "Credit stop - check with accounts", "niamh", TwoPm, TimeSpan.Zero),
            (order.Status, order.HoldNote, order.HeldBy, order.HeldUtc!.Value, order.HeldUtc.Value.Offset));
        // The cut-off can no longer accept it.
        Assert.Throws<InvalidOperationException>(() => order.Accept(CutOff));
    }

    [Theory] // H2
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Credit\u0007stop")]
    public void Should_RefuseTheHold_When_TheNoteIsMissingOrUnusable(string note)
    {
        ReceivedOrder order = Pending();

        Assert.Throws<ArgumentException>(() => order.Hold(note, "niamh", TwoPm));
        Assert.Equal(OrderLifecycleStatus.Pending, order.Status);
    }

    [Fact] // H2: the note's length limit
    public void Should_AcceptANoteOfTheMaximumLengthOnly_When_HoldingAnOrder()
    {
        Assert.Throws<ArgumentException>(() => Pending().Hold(new string('n', ReceivedOrder.MaximumHoldNoteLength + 1), "niamh", TwoPm));
        ReceivedOrder order = Pending();
        order.Hold("Line one\nLine two" + new string('n', ReceivedOrder.MaximumHoldNoteLength - 17), "niamh", TwoPm);
        Assert.Equal(ReceivedOrder.MaximumHoldNoteLength, order.HoldNote!.Length);
    }

    [Fact] // H3 and Q2: nothing follows Release or Reject
    public void Should_RefuseTheHold_When_TheOrderIsAcceptedHeldOrRejected()
    {
        ReceivedOrder accepted = Pending();
        accepted.Accept(CutOff);
        ReceivedOrder held = Pending();
        held.Hold("Credit stop", "niamh", TwoPm);
        ReceivedOrder rejected = Pending();
        rejected.Reject("Account on hold", "niamh", TwoPm);

        foreach (ReceivedOrder order in new[] { accepted, held, rejected })
            Assert.Throws<InvalidOperationException>(() => order.Hold("Again", "niamh", CutOff));
        Assert.Throws<InvalidOperationException>(() => accepted.Reject("Too late", "niamh", CutOff));
        Assert.Throws<InvalidOperationException>(() => rejected.Reject("Again", "niamh", CutOff));
    }

    [Fact] // R1 and R2
    public void Should_RejectWithItsReason_When_TheOrderIsPendingOrHeld()
    {
        ReceivedOrder pending = Pending();
        ReceivedOrder held = Pending();
        held.Hold("Credit stop - check with accounts", "niamh", TwoPm);

        pending.Reject(" Account on hold ", "niamh", TwoPm);
        held.Reject("Account on hold", "orla", TwoPm.AddMinutes(30));

        Assert.Equal((OrderLifecycleStatus.Rejected, "Account on hold", "niamh", TwoPm, (DateTimeOffset?)null),
            (pending.Status, pending.RejectionReason, pending.RejectedBy, pending.RejectedUtc!.Value, pending.AcceptedUtc));
        // A rejected hold keeps the hold as history.
        Assert.Equal((OrderLifecycleStatus.Rejected, "orla", "Credit stop - check with accounts"), (held.Status, held.RejectedBy, held.HoldNote));
        Assert.Throws<InvalidOperationException>(() => pending.Accept(CutOff));
    }

    [Fact] // R3
    public void Should_RefuseTheRejection_When_TheReasonIsMissingOrTooLong()
    {
        Assert.Throws<ArgumentException>(() => Pending().Reject(" ", "niamh", TwoPm));
        Assert.Throws<ArgumentException>(() => Pending().Reject(new string('r', ReceivedOrder.MaximumRejectionReasonLength + 1), "niamh", TwoPm));
        Assert.Throws<ArgumentException>(() => Pending().Reject("Account on hold", " ", TwoPm));
    }

    [Fact] // L1 at the rule level: accepted at once, before its cut-off
    public void Should_AcceptAtOnceBeforeTheCutOff_When_AHeldOrderIsReleased()
    {
        ReceivedOrder order = Pending();
        order.Hold("Credit stop", "niamh", TwoPm);

        order.Release(TwoPm.AddMinutes(10));

        Assert.Equal((OrderLifecycleStatus.Accepted, TwoPm.AddMinutes(10), "Credit stop"), (order.Status, order.AcceptedUtc!.Value, order.HoldNote));
        Assert.Equal(order.Id, OrderReleaseRequest.For(order, OrderReleaseRequest.Captured(order, Body(order)).Lines).OrderId);
    }

    [Fact] // L2
    public void Should_RefuseTheRelease_When_TheOrderIsNotHeld()
    {
        ReceivedOrder accepted = Pending();
        accepted.Accept(CutOff);
        ReceivedOrder rejected = Pending();
        rejected.Reject("Account on hold", "niamh", TwoPm);

        foreach (ReceivedOrder order in new[] { Pending(), accepted, rejected })
            Assert.Throws<InvalidOperationException>(() => order.Release(TwoPm));
    }

    [Fact]
    public void Should_RecordTheStepWithWhoMadeIt_When_HeadOfficeDecides()
    {
        ReceivedOrder order = Pending();
        order.Hold("Credit stop", "niamh", TwoPm);

        OrderLifecycleEvent step = OrderLifecycleEvent.ByHeadOffice(order, 1, OrderLifecycleStatus.Pending, "niamh", TwoPm);

        Assert.Equal((2, (OrderLifecycleStatus?)OrderLifecycleStatus.Pending, OrderLifecycleStatus.Held, OrderLifecycleCause.HeadOffice, "niamh", TwoPm),
            (step.Sequence, step.FromStatus, step.ToStatus, step.Cause, step.Actor, step.OccurredUtc));
    }

    private static ReceivedOrder Pending()
    {
        OrderSnapshotRef snapshot = new("1.2", Received);
        Guid location = Guid.NewGuid();
        TabletOrder order = new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.ReadyToSend, location,
            location, "colm", new DateOnly(2026, 12, 10), null, snapshot, [Line(snapshot)]);
        return ReceivedOrder.Pending(order, Received, CutOff);
    }

    private static OrderLine Line(OrderSnapshotRef snapshot) => new(Guid.NewGuid(), Guid.NewGuid(), "P-1", "Product 1", 12m, "Each",
        new OrderLinePrice(8.95m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
            [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 8.95m, true)]), snapshot);

    private static string Body(ReceivedOrder order)
    {
        OrderSnapshotRef snapshot = new("1.2", Received);
        return System.Text.Json.JsonSerializer.Serialize(new TabletOrder(OrderContract.Schema, OrderContract.CurrentVersion, order.Id,
            OrderState.ReadyToSend, order.LocationId, order.OrderedById, "colm", order.TakenOn, null, snapshot, [Line(snapshot)]),
            OrderJsonContext.Default.TabletOrder);
    }
}
