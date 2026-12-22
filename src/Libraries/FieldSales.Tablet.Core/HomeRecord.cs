using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core;

public sealed record HomeCounter(string Id, string Label, int Count, string Href, string? Detail = null);
public sealed record HomeCall(Guid Id, DateTimeOffset SavedAt, string Channel);
public sealed record HomeOrder(Guid Id, DateTimeOffset SavedAt, OrderStanding Standing, int Lines)
{
    public string State => Standing switch
    {
        OrderStanding.InProgress => "In Progress",
        OrderStanding.ReadyToSend => "Ready to Send",
        OrderStanding.Sending => "Sending",
        OrderStanding.NeedsAttention => "Needs Attention",
        OrderStanding.Sent => "Sent",
        _ => "Unavailable"
    };
}
public sealed record HomeDayLocation(HomeLocation Location, bool IsPlanned, IReadOnlyList<HomeCall> Calls, IReadOnlyList<HomeOrder> Orders)
{
    public bool Done => Calls.Count > 0;
}
public sealed record HomeDaySection(string Id, string Title, IReadOnlyList<HomeDayLocation> Locations, string? EmptyText = null);
public sealed record HomeDayRecord(DateOnly Day, IReadOnlyList<HomeCounter> Counters, IReadOnlyList<HomeDaySection> Sections, bool HasUnreadableActivity = false);

/// <summary>Today's local record, including confirmed work. No network, capture changes or visit planning.</summary>
public sealed class HomeRecordReader(RepWorkspace workspace, TimeProvider clock)
{
    /// <param name="planned">An ordered, already-resolved plan supplied by future visit planning.
    /// Production currently supplies none; checkpoint fixtures exercise this composition boundary.</param>
    public HomeDayRecord Read(IReadOnlyList<HomeLocation>? planned = null)
    {
        planned ??= [];
        DateOnly today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        UnsentStore store = new(workspace);
        IReadOnlyList<HomeStoredWork> work = store.ReadHomeWork(today);
        SnapshotStore? snapshot = File.Exists(workspace.SnapshotPath) ? new(workspace, clock) : null;
        HomeCounter[] counters = BuildCounters(work, store, snapshot);
        Dictionary<Guid, HomeLocation> identities = BuildLocationIdentities(planned, snapshot);
        Dictionary<Guid, List<HomeCall>> calls = [];
        Dictionary<Guid, List<HomeOrder>> orders = [];
        bool unreadable = AccumulateWork(work, today, calls, orders);
        HomeDaySection[] sections = BuildSections(planned, snapshot, identities, calls, orders);
        return new(today, counters, sections, unreadable);
    }

    private static HomeCounter[] BuildCounters(IReadOnlyList<HomeStoredWork> work, UnsentStore store, SnapshotStore? snapshot)
    {
        int total = work.Count(row => row.SentUtc is null);
        int attention = work.Count(row => row.SentUtc is null && row.Item.Rejection is not null);
        // T-8.5.1 (S8, S11): orders with lines the rep hasn't told the shop about, shown only while there are some.
        IReadOnlyList<OrderWithRemovedLines> removed = snapshot?.ReadRemovedLines() ?? [];
        int notSupplied = removed.Count == 0 ? 0
            : NotSuppliedOrders.Untold(removed, store.ReadToldForOrders([.. removed.Select(order => order.OrderId)])).Count;
        HomeCounter unsent = new("unsent", "Unsent", total, "/sync", attention == 0 ? null
            : attention == 1 ? "1 needs attention" : $"{attention} need attention");
        return notSupplied == 0 ? [unsent] : [unsent, new("not-supplied", "Not supplied", notSupplied, "/not-supplied")];
    }

    private static Dictionary<Guid, HomeLocation> BuildLocationIdentities(
        IReadOnlyList<HomeLocation> planned, SnapshotStore? snapshot)
    {
        Dictionary<Guid, HomeLocation> identities = snapshot?.ReadLocations().ToDictionary(row => row.Id) ?? [];
        foreach (HomeLocation location in planned) identities.TryAdd(location.Id, location);
        return identities;
    }

    private bool AccumulateWork(
        IReadOnlyList<HomeStoredWork> work, DateOnly today,
        Dictionary<Guid, List<HomeCall>> calls, Dictionary<Guid, List<HomeOrder>> orders)
    {
        bool unreadable = false;
        foreach (HomeStoredWork row in work)
        {
            if (row.Item.Kind == UnsentKind.Call && !AddCall(row.Item, today, calls)) unreadable = true;
            else if (row.Item.Kind == UnsentKind.Order && !AddOrder(row, today, orders)) unreadable = true;
        }
        return unreadable;
    }

    private bool AddCall(UnsentItem item, DateOnly today, Dictionary<Guid, List<HomeCall>> calls)
    {
        if (ReadableCall(item, workspace.RepSubject) is not { } call) return false;
        if (call.CalledOn != today) return true;
        if (!calls.TryGetValue(call.LocationId, out var entries)) calls[call.LocationId] = entries = [];
        entries.Add(new(call.Id, TimeZoneInfo.ConvertTime(call.SavedAt, clock.LocalTimeZone), CallContract.Label(call.Channel)));
        return true;
    }

    private bool AddOrder(HomeStoredWork row, DateOnly today, Dictionary<Guid, List<HomeOrder>> orders)
    {
        if (ReadableOrder(row.Item, workspace.RepSubject) is not { } order) return false;
        if (order.TakenOn != today) return true;
        OrderStanding state = OrderStandingRules.Resolve(
            row.SentUtc is not null, row.Claimed, row.Item.Rejection is not null, order.State);
        if (!orders.TryGetValue(order.LocationId, out var entries)) orders[order.LocationId] = entries = [];
        entries.Add(new(order.Id, TimeZoneInfo.ConvertTime(row.Item.SavedUtc, clock.LocalTimeZone), state, order.Lines.Count));
        return true;
    }

    private static HomeDaySection[] BuildSections(
        IReadOnlyList<HomeLocation> planned, SnapshotStore? snapshot, Dictionary<Guid, HomeLocation> identities,
        Dictionary<Guid, List<HomeCall>> calls, Dictionary<Guid, List<HomeOrder>> orders)
    {
        HashSet<Guid> plannedIds = [.. planned.Select(location => location.Id)];
        HomeDayLocation[] plannedRows = planned.DistinctBy(location => location.Id)
            .Select(location => BuildLocationRow(location.Id, true, snapshot, identities, calls, orders)).ToArray();
        HomeDayLocation[] unplanned = calls.Keys.Concat(orders.Keys).Distinct().Where(id => !plannedIds.Contains(id))
            .Select(id => BuildLocationRow(id, false, snapshot, identities, calls, orders))
            .OrderBy(row => row.Location.TownName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Location.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Location.Id).ToArray();
        return
        [
            new("today", "Today", plannedRows, "No visits scheduled today"),
            new("unplanned", "Unplanned today", unplanned, "No unplanned activity today")
        ];
    }

    private static HomeDayLocation BuildLocationRow(
        Guid id, bool isPlanned, SnapshotStore? snapshot, Dictionary<Guid, HomeLocation> identities,
        Dictionary<Guid, List<HomeCall>> calls, Dictionary<Guid, List<HomeOrder>> orders)
    {
        if (!identities.TryGetValue(id, out HomeLocation? location))
        {
            var retained = snapshot?.ReadLocation(id)?.Location;
            location = retained is null ? new(id, "Shop details unavailable", "", "")
                : new(id, retained.Name, retained.Town.Name, retained.CustomerName);
            identities[id] = location;
        }
        return new(location, isPlanned,
            calls.GetValueOrDefault(id, []).OrderBy(call => call.SavedAt).ThenBy(call => call.Id).ToArray(),
            orders.GetValueOrDefault(id, []).OrderBy(order => order.SavedAt).ThenBy(order => order.Id).ToArray());
    }

    /// <summary>The Call in <paramref name="item"/> when the Home record can show it; null when it is unreadable here.</summary>
    internal static TabletCall? ReadableCall(UnsentItem item, string rep) =>
        CallStore.Parse(item) is { } call && call.Version == CallContract.CurrentVersion && call.Id == item.Id
            && call.CapturingRep == rep && call.LocationId != Guid.Empty && call.CalledOn != default && call.SavedAt != default
            && Enum.IsDefined(call.Channel) ? call : null;

    /// <summary>The order in <paramref name="item"/> when the Home record can show it; null when it is unreadable here.</summary>
    internal static TabletOrder? ReadableOrder(UnsentItem item, string rep) =>
        OrderStore.Parse(item) is { } order && order.Version == OrderContract.CurrentVersion && order.Id == item.Id
            && order.CapturingRep == rep && order.LocationId != Guid.Empty && order.TakenOn != default && order.Lines is not null
            && Enum.IsDefined(order.State) ? order : null;
}
