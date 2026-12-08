using System.Globalization;
using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core;

/// <summary>A sent order as T-08 reads it: the status line, head office's reason when it was rejected, and what was despatched of
/// each line.</summary>
public sealed record SentOrderSummary(string Headline, string? Reason, IReadOnlyDictionary<Guid, string> Lines);

/// <summary>The wording of a sent order's last known status (T-7.5.1, WI-075 D3–D6). The status line is dated only when the last
/// Sync was before today in Ireland (BR-NEW-007, T8.1); the reason and the line figures never are. A held order never shows the
/// hold note, which the snapshot doesn't carry.</summary>
public static class SentOrderText
{
    public const string Rejected = "Rejected";
    public const string PartlySent = "Accepted, partly sent";
    public const string SentInFull = "Accepted, sent in full";

    public static SentOrderSummary For(SentOrderStatus status, IReadOnlyList<OrderLine> lines, DateTimeOffset now)
    {
        string headline = status.Status switch
        {
            SnapshotOrderStatuses.Pending => OrderViewContract.Pending,
            SnapshotOrderStatuses.Held => OrderStatusWording.OnHold,
            SnapshotOrderStatuses.Rejected => Rejected,
            SnapshotOrderStatuses.Accepted => Fulfilment(status.Despatches, lines),
            _ => throw new ArgumentOutOfRangeException(nameof(status), status.Status, "Not an order status.")
        };
        DateOnly synced = BusinessCalendar.Today(status.SyncedUtc);
        if (synced < BusinessCalendar.Today(now)) headline += $" — as of {synced.ToString("ddd d MMM", CultureInfo.InvariantCulture)}";
        Dictionary<Guid, string> lineText = [];
        foreach (OrderLine line in lines)
            if (Line(line, status.Despatches) is { } text) lineText[line.Id] = text;
        return new(headline, status.Status == SnapshotOrderStatuses.Rejected ? status.RejectionReason : null, lineText);
    }

    /// <summary>"24 sent to customer 12 Oct · 12 outstanding": each day something went, oldest first, then what is still to go.
    /// Nothing until something has gone (D4).</summary>
    public static string? Line(OrderLine line, IReadOnlyList<SnapshotOrderDespatch> despatches)
    {
        SnapshotOrderDespatch[] sent = [.. despatches.Where(row => row.LineId == line.Id).OrderBy(row => row.DespatchedOn)];
        if (sent.Length == 0) return null;
        List<string> parts = [.. sent.Select(row =>
            $"{Quantity(row.Quantity, line.Unit)} sent to customer {row.DespatchedOn.ToString("d MMM", CultureInfo.InvariantCulture)}")];
        decimal outstanding = line.Quantity - sent.Sum(row => row.Quantity);
        if (outstanding > 0m) parts.Add($"{Quantity(outstanding, line.Unit)} outstanding");
        return string.Join(" · ", parts);
    }

    private static string Fulfilment(IReadOnlyList<SnapshotOrderDespatch> despatches, IReadOnlyList<OrderLine> lines)
    {
        if (despatches.Count == 0) return OrderViewContract.Accepted;
        bool all = lines.All(line => despatches.Where(row => row.LineId == line.Id).Sum(row => row.Quantity) >= line.Quantity);
        return all ? SentInFull : PartlySent;
    }

    private static string Quantity(decimal quantity, string unit) => unit == "Each"
        ? quantity.ToString("0.###", CultureInfo.InvariantCulture)
        : $"{quantity.ToString("0.###", CultureInfo.InvariantCulture)} {unit}";
}
