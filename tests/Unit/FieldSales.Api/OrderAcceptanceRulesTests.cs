using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 4: an order is accepted only from Pending and only at or after its cut-off.
[Trait("Category", "Unit")]
public sealed class OrderAcceptanceRulesTests
{
    private static readonly DateTimeOffset Received = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CutOff = new(2026, 12, 10, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Should_RecordWhenItWasAccepted_When_TheOrderIsAcceptedAfterItsCutOff()
    {
        ReceivedOrder order = Pending(CutOff);

        order.Accept(CutOff.AddMinutes(20).ToOffset(TimeSpan.FromHours(1)));

        Assert.Equal((OrderLifecycleStatus.Accepted, CutOff.AddMinutes(20), TimeSpan.Zero),
            (order.Status, order.AcceptedUtc!.Value, order.AcceptedUtc.Value.Offset));
    }

    [Fact]
    public void Should_RefuseToAccept_When_TheCutOffHasNotArrived() =>
        Assert.Throws<InvalidOperationException>(() => Pending(CutOff).Accept(CutOff.AddTicks(-1)));

    [Fact]
    public void Should_RefuseToAccept_When_TheOrderHasNoCutOff() =>
        Assert.Throws<InvalidOperationException>(() => Pending(null).Accept(CutOff));

    [Fact]
    public void Should_RefuseToAcceptTwice_When_TheOrderIsAlreadyAccepted()
    {
        ReceivedOrder order = Pending(CutOff);
        order.Accept(CutOff);

        Assert.Throws<InvalidOperationException>(() => order.Accept(CutOff.AddMinutes(1)));
        Assert.Equal(CutOff, order.AcceptedUtc);
    }

    [Fact]
    public void Should_RefuseARelease_When_TheOrderIsNotAccepted() =>
        Assert.Throws<InvalidOperationException>(() => OrderReleaseRequest.For(Pending(CutOff), "{}"));

    private static ReceivedOrder Pending(DateTimeOffset? due)
    {
        OrderSnapshotRef snapshot = new("1.2", Received);
        Guid location = Guid.NewGuid();
        TabletOrder order = new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.ReadyToSend, location,
            location, "colm", new DateOnly(2026, 12, 10), null, snapshot, []);
        return ReceivedOrder.Pending(order, Received, due);
    }
}
