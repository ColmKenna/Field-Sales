namespace FieldSales.Api.Ordering;

/// <summary>Why an order moved in its lifecycle.</summary>
/// <remarks>Acceptance at the cut-off adds its own cause with T-7.1.1's later increments (WI-067).</remarks>
public enum OrderLifecycleCause { TabletUpload }

/// <summary>One step an order took in its lifecycle, kept for audit (T-7.1.1). Events are only ever appended: the
/// database refuses to change or remove one.</summary>
/// <remarks>Each order numbers its events from 1, and the order and number together are the key, so two writers can
/// never both record the same step. The first event is the order's entry into Pending, with no earlier status; it is
/// written with the order, at the server's first receipt, in the same transaction.</remarks>
public sealed class OrderLifecycleEvent
{
    public const int FirstSequence = 1;

    private OrderLifecycleEvent() { }

    public Guid OrderId { get; private set; }
    public int Sequence { get; private set; }
    public OrderLifecycleStatus? FromStatus { get; private set; }
    public OrderLifecycleStatus ToStatus { get; private set; }
    public OrderLifecycleCause Cause { get; private set; }
    public DateTimeOffset OccurredUtc { get; private set; }

    /// <summary>The order's entry into Pending when a tablet's upload is first received.</summary>
    public static OrderLifecycleEvent Received(ReceivedOrder order) => new()
    {
        OrderId = order.Id, Sequence = FirstSequence, FromStatus = null, ToStatus = OrderLifecycleStatus.Pending,
        Cause = OrderLifecycleCause.TabletUpload, OccurredUtc = order.ReceivedUtc
    };
}
