using System.Globalization;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core;

/// <summary>One row of T-05's Recent list: a call or order this tablet sent from the shop, and the screen that shows it.</summary>
public sealed record RecentItem(UnsentKind Kind, Guid Id, string Text, DateTimeOffset SavedUtc);

/// <summary>T-05's Recent list (WI-075 D2): the calls and orders this tablet sent from the shop, newest first, at most five.
/// An order carries its last known status from the downloaded day; with none yet it reads "Sent".</summary>
public static class RecentSentWork
{
    public const int Shown = 5;
    public const string None = "No recent calls or orders.";
    public const string AwaitingStatus = "Sent";

    public static IReadOnlyList<RecentItem> Read(RepWorkspace workspace, Guid locationId, TimeProvider clock)
    {
        if (!File.Exists(workspace.UnsentPath)) return [];
        IReadOnlyList<SentItem> sent = new UnsentStore(workspace).ReadSent(locationId);
        IReadOnlyDictionary<Guid, SentOrderStatus> statuses = new SnapshotStore(workspace, clock).ReadSentOrderStatuses(locationId);
        DateTimeOffset now = clock.GetUtcNow();
        List<RecentItem> rows = [];
        foreach (SentItem item in sent)
        {
            if (item.Item.Kind == UnsentKind.Order && OrderStore.Parse(item.Item) is { } order && order.LocationId == locationId)
                rows.Add(new(UnsentKind.Order, order.Id, OrderText(order, statuses.GetValueOrDefault(order.Id), now), item.Item.SavedUtc));
            else if (item.Item.Kind == UnsentKind.Call && CallStore.Parse(item.Item) is { } call && call.LocationId == locationId)
                rows.Add(new(UnsentKind.Call, call.Id, CallText(call), item.Item.SavedUtc));
        }
        return [.. rows.OrderByDescending(row => row.SavedUtc).ThenBy(row => row.Id).Take(Shown)];
    }

    /// <summary>"Order · 2 lines · Accepted, partly sent".</summary>
    public static string OrderText(TabletOrder order, SentOrderStatus? status, DateTimeOffset now) =>
        $"Order · {order.Lines.Count} {(order.Lines.Count == 1 ? "line" : "lines")} · "
        + (status is null ? AwaitingStatus : SentOrderText.For(status, order.Lines, now).Headline);

    /// <summary>"Call 3 Sep · In person · Pitch notes".</summary>
    public static string CallText(TabletCall call) =>
        string.Join(" · ", new[] { $"Call {call.CalledOn.ToString("d MMM", CultureInfo.InvariantCulture)}", call.Content.Summary }
            .Where(part => part.Length > 0));
}
