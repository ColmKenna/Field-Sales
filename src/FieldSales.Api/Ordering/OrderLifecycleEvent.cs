namespace FieldSales.Api.Ordering;

/// <summary>Why an order moved in its lifecycle. <see cref="ReceiveCheck"/> is the hold the upload snapshot check gives an order:
/// as it is received, or at its cut-off for an order received before uploads were checked.</summary>
public enum OrderLifecycleCause { TabletUpload, CutOff, HeadOffice, ReceiveCheck }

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
    /// <summary>The Head Office User who made the step, for a <see cref="OrderLifecycleCause.HeadOffice"/> step only.</summary>
    public string? Actor { get; private set; }

    /// <summary>The order's entry into Pending when a tablet's upload is first received.</summary>
    public static OrderLifecycleEvent Received(ReceivedOrder order) => new()
    {
        OrderId = order.Id, Sequence = FirstSequence, FromStatus = null, ToStatus = OrderLifecycleStatus.Pending,
        Cause = OrderLifecycleCause.TabletUpload, OccurredUtc = order.ReceivedUtc
    };

    /// <summary>The hold an order is given as it is received (upload snapshot check), straight after its entry into
    /// Pending.</summary>
    public static OrderLifecycleEvent HeldOnReceipt(ReceivedOrder order) => new()
    {
        OrderId = order.Id, Sequence = FirstSequence + 1, FromStatus = OrderLifecycleStatus.Pending, ToStatus = OrderLifecycleStatus.Held,
        Cause = OrderLifecycleCause.ReceiveCheck,
        OccurredUtc = order.HeldUtc ?? throw new InvalidOperationException($"Order {order.Id} hasn't been held.")
    };

    /// <summary>The hold the upload snapshot check gives, at its cut-off, an order received before uploads were checked.</summary>
    public static OrderLifecycleEvent HeldAtCutOff(ReceivedOrder order, int lastSequence) => new()
    {
        OrderId = order.Id, Sequence = Math.Max(lastSequence + 1, FirstSequence + 1), FromStatus = OrderLifecycleStatus.Pending,
        ToStatus = OrderLifecycleStatus.Held, Cause = OrderLifecycleCause.ReceiveCheck,
        OccurredUtc = order.HeldUtc ?? throw new InvalidOperationException($"Order {order.Id} hasn't been held.")
    };

    /// <summary>The order's acceptance at its cut-off, after its last recorded step.</summary>
    /// <remarks>An order received before the audit existed has no first step; its acceptance is still step 2, so the
    /// missing step 1 shows that its earlier history wasn't recorded (WI-067 D4.2).</remarks>
    public static OrderLifecycleEvent Accepted(ReceivedOrder order, int lastSequence) => new()
    {
        OrderId = order.Id, Sequence = Math.Max(lastSequence + 1, FirstSequence + 1), FromStatus = OrderLifecycleStatus.Pending,
        ToStatus = OrderLifecycleStatus.Accepted, Cause = OrderLifecycleCause.CutOff,
        OccurredUtc = order.AcceptedUtc ?? throw new InvalidOperationException($"Order {order.Id} hasn't been accepted.")
    };

    /// <summary>A step head office made by hand (T-7.2.1): a hold, a rejection or a release, after the order's last step.</summary>
    public static OrderLifecycleEvent ByHeadOffice(ReceivedOrder order, int lastSequence, OrderLifecycleStatus from, string actor,
        DateTimeOffset occurredUtc) => new()
    {
        OrderId = order.Id, Sequence = Math.Max(lastSequence + 1, FirstSequence + 1), FromStatus = from, ToStatus = order.Status,
        Cause = OrderLifecycleCause.HeadOffice, Actor = actor, OccurredUtc = occurredUtc.ToUniversalTime()
    };
}