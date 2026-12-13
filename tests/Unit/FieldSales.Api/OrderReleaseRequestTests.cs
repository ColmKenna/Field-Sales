using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class OrderReleaseRequestTests
{
    private static readonly DateTimeOffset Received = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CutOff = new(2026, 12, 10, 16, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 5)]
    [InlineData(3, 15)]
    [InlineData(4, 60)]
    [InlineData(10, 60)]
    public void Should_FollowBackoffSchedule_When_ComputingRetryDelay(int failedAttempts, int expectedMinutes) =>
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), OrderReleaseRequest.RetryDelay(failedAttempts));

    [Fact]
    public void Should_RecordConfirmedOutcomeAndClearLastFailure_When_Pending()
    {
        OrderReleaseRequest release = CreatePendingRelease();
        release.Record(new WarehouseSendResult(WarehouseSendOutcome.Transient, Failure: "Temporary timeout"), CutOff.AddMinutes(1));
        DateTimeOffset confirmedAt = CutOff.AddMinutes(2);

        OrderReleaseLogEntry entry = release.Record(
            new WarehouseSendResult(WarehouseSendOutcome.Confirmed, WarehouseReference: "WH-42"),
            confirmedAt);

        Assert.Equal(OrderReleaseStatus.Confirmed, release.Status);
        Assert.Equal(confirmedAt, release.ConfirmedUtc);
        Assert.Equal("WH-42", release.WarehouseReference);
        Assert.Null(release.LastFailure);
        Assert.Equal(2, release.Attempts);
        Assert.Equal((OrderReleaseLogKind.Confirmed, "WH-42"), (entry.Kind, entry.Detail));
    }

    [Fact]
    public void Should_RecordTransientOutcomeAndTruncateFailure_When_Pending()
    {
        OrderReleaseRequest release = CreatePendingRelease();
        string longFailure = new('x', OrderReleaseRequest.MaximumFailureLength + 250);
        DateTimeOffset attemptedAt = CutOff.AddMinutes(1);

        OrderReleaseLogEntry entry = release.Record(
            new WarehouseSendResult(WarehouseSendOutcome.Transient, Failure: longFailure),
            attemptedAt);

        Assert.Equal(OrderReleaseStatus.Pending, release.Status);
        Assert.Equal(1, release.Attempts);
        Assert.Equal(attemptedAt + TimeSpan.FromMinutes(1), release.NextAttemptUtc);
        Assert.Equal(OrderReleaseRequest.MaximumFailureLength, release.LastFailure!.Length);
        Assert.Equal(OrderReleaseLogKind.Failed, entry.Kind);
        Assert.Equal(release.LastFailure, entry.Detail);
    }

    [Fact]
    public void Should_RecordRejectedOutcomeAndTruncateFailure_When_Pending()
    {
        OrderReleaseRequest release = CreatePendingRelease();
        string longFailure = new('y', OrderReleaseRequest.MaximumFailureLength + 100);
        DateTimeOffset attemptedAt = CutOff.AddMinutes(1);

        OrderReleaseLogEntry entry = release.Record(
            new WarehouseSendResult(WarehouseSendOutcome.Rejected, Failure: longFailure),
            attemptedAt);

        Assert.Equal(OrderReleaseStatus.Rejected, release.Status);
        Assert.Equal(attemptedAt, release.RejectedUtc);
        Assert.Equal(OrderReleaseRequest.MaximumFailureLength, release.LastFailure!.Length);
        Assert.Equal(OrderReleaseLogKind.Rejected, entry.Kind);
    }

    [Fact]
    public void Should_ThrowInvalidOperationException_When_RecordingOnNonPendingRelease()
    {
        OrderReleaseRequest release = CreatePendingRelease();
        release.Record(new WarehouseSendResult(WarehouseSendOutcome.Confirmed, WarehouseReference: "WH-1"), CutOff);

        Assert.Throws<InvalidOperationException>(() =>
            release.Record(new WarehouseSendResult(WarehouseSendOutcome.Confirmed, WarehouseReference: "WH-2"), CutOff.AddMinutes(1)));
    }

    [Fact]
    public void Should_ResetToPendingAndLogActor_When_ReplayingRejectedRelease()
    {
        OrderReleaseRequest release = CreatePendingRelease();
        release.Record(new WarehouseSendResult(WarehouseSendOutcome.Rejected, Failure: "Unknown SKU"), CutOff.AddMinutes(1));
        DateTimeOffset replayedAt = CutOff.AddHours(2);

        OrderReleaseLogEntry entry = release.Replay(replayedAt, "niamh");

        Assert.Equal(OrderReleaseStatus.Pending, release.Status);
        Assert.Null(release.RejectedUtc);
        Assert.Equal(0, release.Attempts);
        Assert.Equal(replayedAt, release.NextAttemptUtc);
        Assert.Equal((OrderReleaseLogKind.Replayed, "niamh", (string?)null), (entry.Kind, entry.Actor, entry.Detail));
    }

    [Fact]
    public void Should_ThrowInvalidOperationException_When_ReplayingNonRejectedRelease()
    {
        OrderReleaseRequest pending = CreatePendingRelease();

        Assert.Throws<InvalidOperationException>(() => pending.Replay(CutOff.AddMinutes(1), "niamh"));
    }

    [Fact]
    public void Should_ThrowInvalidOperationException_When_CreatingReleaseFromUnacceptedOrderOrWithNoLines()
    {
        (ReceivedOrder pending, TabletOrder captured) = CreateOrderPair();
        Assert.Throws<InvalidOperationException>(() => OrderReleaseRequest.For(pending, captured.Lines));

        pending.Accept(CutOff);

        Assert.Throws<InvalidOperationException>(() => OrderReleaseRequest.For(pending, []));
        Assert.Equal(captured.Lines.Select(line => line.Id),
            JsonSerializer.Deserialize(OrderReleaseRequest.For(pending, captured.Lines).Body, WarehouseJsonContext.Default.WarehouseRelease)!
                .Lines.Select(line => line.LineId));
    }

    [Fact]
    public void Should_ThrowInvalidOperationException_When_TheReceivedBodyDoesNotDescribeTheOrder()
    {
        (ReceivedOrder order, TabletOrder captured) = CreateOrderPair();
        TabletOrder mismatched = captured with { Id = Guid.NewGuid() };
        TabletOrder emptyLines = captured with { Lines = [] };

        Assert.Throws<InvalidOperationException>(() => OrderReleaseRequest.Captured(order, JsonSerializer.Serialize(mismatched, OrderContract.JsonOptions)));
        Assert.Throws<InvalidOperationException>(() => OrderReleaseRequest.Captured(order, JsonSerializer.Serialize(emptyLines, OrderContract.JsonOptions)));
        Assert.Throws<InvalidOperationException>(() => OrderReleaseRequest.Captured(order, "null"));
        Assert.Equal(captured.Lines.Select(line => line.Id),
            OrderReleaseRequest.Captured(order, JsonSerializer.Serialize(captured, OrderContract.JsonOptions)).Lines.Select(line => line.Id));
    }

    private static (ReceivedOrder Order, TabletOrder Captured) CreateOrderPair()
    {
        OrderSnapshotRef snapshot = new("1.2", Received);
        Guid location = Guid.NewGuid();
        OrderLine line = new(Guid.NewGuid(), Guid.NewGuid(), "SUN-30", "SPF30", 12m, "Each",
            new OrderLinePrice(8.95m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, []), snapshot);
        TabletOrder captured = new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.ReadyToSend,
            location, location, "colm", new DateOnly(2026, 12, 10), null, snapshot, [line]);
        return (ReceivedOrder.Pending(captured, Received, CutOff), captured);
    }

    private static OrderReleaseRequest CreatePendingRelease()
    {
        (ReceivedOrder order, TabletOrder captured) = CreateOrderPair();
        order.Accept(CutOff);
        return OrderReleaseRequest.For(order, captured.Lines);
    }
}
