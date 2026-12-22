using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Ordering;

/// <summary>What a tablet sent: an order, a Call, or a told record (T-8.5.1).</summary>
public enum ReceivedWorkKind { Order, Call, Told }

/// <summary>One item a tablet sent, keyed by the id the tablet gave it at capture, with its body exactly as received.</summary>
/// <remarks>The first version received is the one kept. A later re-send with a different body is counted here, never
/// stored: the rep's tablet could not change an item after it was finished when this was written (D1).</remarks>
public sealed class ReceivedWork
{
    private ReceivedWork() { }

    public Guid Id { get; private set; }
    public ReceivedWorkKind Kind { get; private set; }
    public string RepSubject { get; private set; } = "";
    public DateTimeOffset ReceivedUtc { get; private set; }
    public string ContentSha256 { get; private set; } = "";
    public string Body { get; private set; } = "";
    public int ResentWithChangesCount { get; private set; }
    public DateTimeOffset? LastResentWithChangesUtc { get; private set; }

    public static ReceivedWork Create(Guid id, ReceivedWorkKind kind, string repSubject, DateTimeOffset receivedUtc,
        string contentSha256, string body) => new()
    {
        Id = id, Kind = kind, RepSubject = repSubject, ReceivedUtc = receivedUtc.ToUniversalTime(),
        ContentSha256 = contentSha256, Body = body
    };
}

/// <summary>Where a received order stands in the order lifecycle.</summary>
/// <remarks><see cref="Accepted"/> feeds the Suggested List's "Ordered recently" (T-5.4.1). Nothing sets it yet: acceptance at
/// the cut-off arrives with T-7.1.1 (WI-067), so until then every received order stays Pending (WI-049 D1). Every move
/// between these is recorded as an <see cref="OrderLifecycleEvent"/>.</remarks>
/// <summary>Where an order is in its lifecycle. Pending waits for its cut-off; head office may Hold it, which keeps the cut-off
/// from accepting it, or Reject it, which ends it (T-7.2.1, H2.9).</summary>
public enum OrderLifecycleStatus { Pending, Accepted, Held, Rejected }

/// <summary>An order received from a tablet. Its lines stay in the received body; this row holds what the order
/// lifecycle needs to find it.</summary>
public sealed class ReceivedOrder
{
    private ReceivedOrder() { }

    public Guid Id { get; private set; }
    public OrderLifecycleStatus Status { get; private set; }
    public Guid LocationId { get; private set; }
    public Guid OrderedById { get; private set; }
    public string CapturingRep { get; private set; } = "";
    public DateOnly TakenOn { get; private set; }
    public Guid? CallId { get; private set; }
    public string SnapshotVersion { get; private set; } = "";
    public DateTimeOffset SnapshotBuiltUtc { get; private set; }
    public DateTimeOffset ReceivedUtc { get; private set; }
    /// <summary>The cut-off this order is accepted at (T-7.1.1): the first one after its first receipt, kept when the
    /// schedule later changes. Empty while acceptance is switched off; the acceptance job then gives it the first cut-off
    /// after it next runs.</summary>
    public DateTimeOffset? DueUtc { get; private set; }
    /// <summary>When the order was actually accepted, which is later than <see cref="DueUtc"/> after an outage, or earlier when
    /// head office released it from a hold.</summary>
    public DateTimeOffset? AcceptedUtc { get; private set; }
    /// <summary>The instant that places the order in a business day (WI-069 D2): its cut-off, or its receipt while it has none.
    /// Computed and stored by the database from <see cref="DueUtc"/> and <see cref="ReceivedUtc"/>, so the order list can
    /// seek a day's orders on an index.</summary>
    public DateTimeOffset EffectiveDateUtc { get; private set; }

    public const int MaximumHoldNoteLength = 500;
    public const int MaximumRejectionReasonLength = 200;
    /// <summary>Who an order held as it was received (upload snapshot check) reads as held by. Not a staff subject, so it
    /// shows as written.</summary>
    public const string ReceiveCheckActor = "Automatic price check";
    /// <summary>Who an order held at its cut-off by the upload check it missed on receipt reads as held by.</summary>
    public const string CutOffCheckActor = "Automatic upload check";

    /// <summary>Head office's internal note on why the order was held; never shown to the rep or customer. Kept after the order is
    /// released or rejected, as the record of the hold.</summary>
    public string? HoldNote { get; private set; }
    /// <summary>When the order was judged against the rep's snapshot (upload snapshot check): at receipt, or at its cut-off
    /// for an order received before uploads were checked. Null until then.</summary>
    public DateTimeOffset? ReceiveCheckedUtc { get; private set; }
    public DateTimeOffset? HeldUtc { get; private set; }
    public string? HeldBy { get; private set; }
    /// <summary>Why head office rejected the order; the rep and customer see it.</summary>
    public string? RejectionReason { get; private set; }
    public DateTimeOffset? RejectedUtc { get; private set; }
    public string? RejectedBy { get; private set; }

    public static ReceivedOrder Pending(TabletOrder order, DateTimeOffset receivedUtc, DateTimeOffset? dueUtc) => new()
    {
        Id = order.Id, Status = OrderLifecycleStatus.Pending, LocationId = order.LocationId, OrderedById = order.OrderedById,
        CapturingRep = order.CapturingRep, TakenOn = order.TakenOn, CallId = order.CallId,
        SnapshotVersion = order.Snapshot.Version, SnapshotBuiltUtc = order.Snapshot.BuiltUtc,
        ReceivedUtc = receivedUtc.ToUniversalTime(), DueUtc = dueUtc?.ToUniversalTime(),
        // Every order received now is judged as it arrives (TabletWorkReceiver).
        ReceiveCheckedUtc = receivedUtc.ToUniversalTime()
    };

    /// <summary>Records that an order received before uploads were checked has now been judged, at its cut-off.</summary>
    public void MarkReceiveChecked(DateTimeOffset at)
    {
        Require(OrderLifecycleStatus.Pending, "checked");
        ReceiveCheckedUtc = at.ToUniversalTime();
    }

    /// <summary>Accepts the order at or after its cut-off, without a person (BR-NEW-009). The caller records the step in
    /// the lifecycle and saves the warehouse release in the same transaction.</summary>
    public void Accept(DateTimeOffset acceptedUtc)
    {
        if (Status != OrderLifecycleStatus.Pending)
            throw new InvalidOperationException($"Only a Pending order can be accepted; order {Id} is {Status}.");
        if (DueUtc is not { } due || acceptedUtc < due)
            throw new InvalidOperationException($"Order {Id} isn't due until its cut-off.");
        Status = OrderLifecycleStatus.Accepted;
        AcceptedUtc = acceptedUtc.ToUniversalTime();
    }

    /// <summary>Holds a Pending order so its cut-off doesn't accept it (H2.9). Allowed while the order is still Pending, even after
    /// its cut-off time if the acceptance job hasn't reached it: the status, read and saved as a concurrency token, decides
    /// which of the two happens.</summary>
    public void Hold(string note, string by, DateTimeOffset at)
    {
        Require(OrderLifecycleStatus.Pending, "held");
        HoldNote = Text(note, MaximumHoldNoteLength, nameof(note));
        HeldBy = Actor(by);
        HeldUtc = at.ToUniversalTime();
        Status = OrderLifecycleStatus.Held;
    }

    /// <summary>Rejects a Pending or Held order with a reason the rep and customer see. Rejected is final.</summary>
    public void Reject(string reason, string by, DateTimeOffset at)
    {
        if (Status is not (OrderLifecycleStatus.Pending or OrderLifecycleStatus.Held))
            throw new InvalidOperationException($"Only a Pending or Held order can be rejected; order {Id} is {Status}.");
        RejectionReason = Text(reason, MaximumRejectionReasonLength, nameof(reason));
        RejectedBy = Actor(by);
        RejectedUtc = at.ToUniversalTime();
        Status = OrderLifecycleStatus.Rejected;
    }

    /// <summary>Releases a held order: it is accepted at once, whatever its cut-off (H2.9). The caller records the step and saves
    /// the warehouse release in the same transaction, as acceptance at the cut-off does.</summary>
    public void Release(DateTimeOffset at)
    {
        Require(OrderLifecycleStatus.Held, "released");
        Status = OrderLifecycleStatus.Accepted;
        AcceptedUtc = at.ToUniversalTime();
    }

    /// <summary>A hold note or rejection reason, trimmed; or why it can't be used.</summary>
    public static string? TextProblem(string? text, int maximumLength) => text?.Trim() switch
    {
        null or "" => "is required.",
        var trimmed when trimmed.Length > maximumLength => $"must be at most {maximumLength} characters.",
        var trimmed when trimmed.Any(character => char.IsControl(character) && character is not ('\r' or '\n')) => "can't contain control characters.",
        _ => null
    };

    private void Require(OrderLifecycleStatus status, string action)
    {
        if (Status != status)
            throw new InvalidOperationException($"Only a {status} order can be {action}; order {Id} is {Status}.");
    }

    private static string Text(string text, int maximumLength, string name) =>
        TextProblem(text, maximumLength) is { } problem ? throw new ArgumentException($"The {name} {problem}", name) : text.Trim();

    private static string Actor(string by) =>
        string.IsNullOrWhiteSpace(by) ? throw new ArgumentException("Say who made the decision.", nameof(by)) : by;
}

/// <summary>One distinct (ProductId, Unit) pair present on a received order, stored append-only beside the order so
/// <c>ProductOrderUnits</c> can count orders per unit via a covering index seek without scanning <see cref="ReceivedWork.Body"/>.</summary>
public sealed class OrderProductUnit
{
    private OrderProductUnit() { }

    internal OrderProductUnit(Guid orderId, Guid productId, string unit)
    {
        OrderId = orderId;
        ProductId = productId;
        Unit = unit;
    }

    public Guid OrderId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Unit { get; private set; } = "";

    public static IEnumerable<OrderProductUnit> From(TabletOrder order) =>
        order.Lines
            .Select(line => (line.ProductId, line.Unit))
            .Distinct()
            .Select(pair => new OrderProductUnit(order.Id, pair.ProductId, pair.Unit));
}

/// <summary>A Call received from a tablet (T-5.3.1). Its full record stays in the received body; this row and its stock
/// entries hold what the next Morning Snapshot needs to find a Location's last Stock Check (T-5.4.1).</summary>
public sealed class ReceivedCall
{
    private ReceivedCall() { }

    public Guid Id { get; private set; }
    public Guid LocationId { get; private set; }
    public string CapturingRep { get; private set; } = "";
    public DateOnly CalledOn { get; private set; }
    public DateTimeOffset SavedAt { get; private set; }
    public CallChannel Channel { get; private set; }
    public DateTimeOffset ReceivedUtc { get; private set; }
    /// <summary>The earlier Call this one follows up (T-5.7.1), as the tablet sent it. That Call may arrive later in the same
    /// Sync, or not at all, so it isn't a foreign key.</summary>
    public Guid? FollowUpOf { get; private set; }
    public List<ReceivedCallStockEntry> StockEntries { get; private set; } = [];
    /// <summary>The Call's Competitor Notes (T-5.8.1), each with its one link type.</summary>
    public List<ReceivedCallCompetitorNote> CompetitorNotes { get; private set; } = [];

    public static ReceivedCall From(TabletCall call, DateTimeOffset receivedUtc) => new()
    {
        Id = call.Id, LocationId = call.LocationId, CapturingRep = call.CapturingRep, CalledOn = call.CalledOn,
        SavedAt = call.SavedAt, Channel = call.Channel, ReceivedUtc = receivedUtc.ToUniversalTime(), FollowUpOf = call.FollowUpOf,
        StockEntries = [.. (call.StockEntries ?? []).Select(entry => new ReceivedCallStockEntry(call.Id, entry))],
        CompetitorNotes = [.. (call.CompetitorNotes ?? []).Select(note => new ReceivedCallCompetitorNote(call.Id, note))]
    };
}

/// <summary>A Competitor Note on a received Call (T-5.8.1): its text and its one link type, with the Range or Category it names, or
/// its products. The names it was captured with stay in the received body, as a stock entry's do. Linked Ranges and Categories
/// are kept as sent: a Call is judged as captured.</summary>
public sealed class ReceivedCallCompetitorNote
{
    private ReceivedCallCompetitorNote() { }

    internal ReceivedCallCompetitorNote(Guid callId, CallCompetitorNote note)
    {
        CallId = callId; Id = note.Id; Text = note.Text; LinkTo = note.LinkTo; RangeId = note.Range?.Id; CategoryId = note.Category?.Id;
        Products = [.. (note.Products ?? []).Select(product => new ReceivedCallCompetitorNoteProduct(callId, note.Id, product.ProductId))];
    }

    public Guid CallId { get; private set; }
    public Guid Id { get; private set; }
    public string Text { get; private set; } = "";
    public CompetitorLinkType LinkTo { get; private set; }
    public Guid? RangeId { get; private set; }
    public Guid? CategoryId { get; private set; }
    public List<ReceivedCallCompetitorNoteProduct> Products { get; private set; } = [];
}

/// <summary>One of our products a received Competitor Note is linked to.</summary>
public sealed class ReceivedCallCompetitorNoteProduct
{
    private ReceivedCallCompetitorNoteProduct() { }

    internal ReceivedCallCompetitorNoteProduct(Guid callId, Guid noteId, Guid productId)
    {
        CallId = callId; NoteId = noteId; ProductId = productId;
    }

    public Guid CallId { get; private set; }
    public Guid NoteId { get; private set; }
    public Guid ProductId { get; private set; }
}

/// <summary>One product on a received Call: its count in its unit, or Not checked (no count), and the rep's Low mark. On a
/// phone Call only mentioned products are kept, so each has a count or Low (T-5.3.2); Out is Low with a count of 0.</summary>
public sealed class ReceivedCallStockEntry
{
    private ReceivedCallStockEntry() { }

    internal ReceivedCallStockEntry(Guid callId, CallStockEntry entry)
    {
        CallId = callId; ProductId = entry.ProductId; Unit = entry.Unit; Count = entry.Count; Low = entry.Low;
    }

    public Guid CallId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Unit { get; private set; } = "";
    public decimal? Count { get; private set; }
    public bool Low { get; private set; }
}
