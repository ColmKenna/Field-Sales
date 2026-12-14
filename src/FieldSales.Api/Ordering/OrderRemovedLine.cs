using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Ordering;

/// <summary>A captured line taken off an order when it was accepted, because its product can no longer be supplied (T-8.4.1,
/// BR-NEW-001). The line stays in the order exactly as it was received, so its quantity and value are read from there. The
/// database refuses to remove a row or to change anything but <see cref="ToldUtc"/>.</summary>
public sealed class OrderRemovedLine
{
    public const string NoLongerAvailable = "no longer available";
    public const string NoLongerInAnActiveRange = "no longer in an active range";
    public const int MaximumReasonTextLength = 100;

    private OrderRemovedLine() { }

    public Guid OrderId { get; private set; }
    public Guid LineId { get; private set; }
    public Guid ProductId { get; private set; }
    public NotOrderableReason Reason { get; private set; }
    /// <summary>The reason in the words head office and the rep read (WI-080 D6).</summary>
    public string ReasonText { get; private set; } = "";
    public DateTimeOffset RemovedUtc { get; private set; }
    /// <summary>When the capturing rep confirmed they told the customer; null until then (WI-080 D5; set by WI-081).</summary>
    public DateTimeOffset? ToldUtc { get; private set; }

    /// <summary>Why a captured line on a product with these facts is removed at acceptance, or null when it is sent (WI-080 D1,
    /// MI-46). Only a product gone for good is removed. One coming back (Temporarily Unavailable) is sent and short-shipped, and an
    /// exhausted Run-out is oversold and routed (E10), not removed.</summary>
    public static NotOrderableReason? ReasonToRemove(ProductAvailabilityFacts facts) => ProductOrderability.Of(facts).Reason switch
    {
        NotOrderableReason.Retired => NotOrderableReason.Retired,
        NotOrderableReason.NoActiveRange => NotOrderableReason.NoActiveRange,
        _ => null
    };

    public static OrderRemovedLine Of(Guid orderId, OrderLine line, NotOrderableReason reason, DateTimeOffset removedUtc)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new()
        {
            OrderId = orderId, LineId = line.Id, ProductId = line.ProductId, Reason = reason,
            ReasonText = reason switch
            {
                NotOrderableReason.Retired => NoLongerAvailable,
                NotOrderableReason.NoActiveRange => NoLongerInAnActiveRange,
                _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Only a product gone for good removes a line.")
            },
            RemovedUtc = removedUtc.ToUniversalTime()
        };
    }

    /// <summary>Records that the rep told the shop at <paramref name="toldUtc"/> (WI-081 D5). A line already told keeps its first
    /// time.</summary>
    public void Tell(DateTimeOffset toldUtc) => ToldUtc ??= toldUtc.ToUniversalTime();

    /// <summary>Takes back the told record made at <paramref name="toldUtc"/> (WI-081 D5): the line is untold again only when that
    /// record is the one that told it, so undoing a record that changed nothing leaves an earlier told time in place.</summary>
    public void Untell(DateTimeOffset toldUtc)
    {
        if (ToldUtc == toldUtc.ToUniversalTime()) ToldUtc = null;
    }

    /// <summary>The captured lines still to be supplied, in captured order: every one but those <paramref name="removed"/> at
    /// acceptance. "Total accepted", despatch and what is outstanding count only these (WI-080 D10).</summary>
    public static IReadOnlyList<OrderLine> Supplied(IReadOnlyList<OrderLine> captured, IReadOnlySet<Guid> removed) =>
        removed.Count == 0 ? captured : [.. captured.Where(line => !removed.Contains(line.Id))];

    /// <summary>The note H-02 reads on an order with <paramref name="removed"/> lines taken off, naming the capturing
    /// <paramref name="rep"/> (WI-080 D7). It is written when the order is read, because the acceptance job runs without a
    /// signed-in user and so can't look up the rep's name.</summary>
    public static string Note(int removed, string rep) => removed == 1
        ? $"1 line could not be supplied and was removed — {rep} prompted to tell the customer"
        : $"{removed} lines could not be supplied and were removed — {rep} prompted to tell the customer";
}
