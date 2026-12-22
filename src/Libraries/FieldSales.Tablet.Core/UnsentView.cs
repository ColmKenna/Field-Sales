using System.Text.Json;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core;

public enum UnsentSection { NeedsAttention, ReadyToSend, InProgress, Other }

/// <summary>The captured work T-01 can name and review, without exposing its raw JSON or server response.</summary>
public sealed record UnsentView(UnsentItem Item, string LocationName, TabletOrder? Order, string? CallChannel)
{
    private readonly UnsentItem? cachedSectionItem;
    private readonly TabletOrder? cachedSectionOrder;
    private readonly UnsentSection cachedSection;

    internal UnsentSection? PrecomputedSection
    {
        init
        {
            if (value is { } section)
            {
                cachedSectionItem = Item;
                cachedSectionOrder = Order;
                cachedSection = section;
            }
        }
    }

    public IReadOnlySet<Guid> MissingProductIds { get; init; } = new HashSet<Guid>();
    /// <summary>The shop the item is for, when its body names one (a Call's page is reached through it, T-5.6.1).</summary>
    public Guid? LocationId { get; init; }
    public string KindLabel => Item.Kind == UnsentKind.ScheduleChange ? "Schedule change" : Item.Kind.ToString();
    public UnsentSection Section =>
        ReferenceEquals(cachedSectionItem, Item) && ReferenceEquals(cachedSectionOrder, Order)
            ? cachedSection
            : Classify(Item, Order);

    public bool CanMarkReady => Item.Kind == UnsentKind.Order && Order is { Lines.Count: > 0 } order
        && (Item.Rejection is null ? order.State == OrderState.InProgress : order.State == OrderState.ReadyToSend);

    internal static UnsentSection Classify(UnsentItem item, JsonElement root)
    {
        if (item.Rejection is not null) return UnsentSection.NeedsAttention;
        if (item.Kind == UnsentKind.Call) return UnsentSection.ReadyToSend;
        if (item.Kind == UnsentKind.Order
            && root.TryGetProperty("state", out JsonElement state) && state.ValueKind == JsonValueKind.String)
        {
            if (state.ValueEquals(nameof(OrderState.ReadyToSend))) return UnsentSection.ReadyToSend;
            if (state.ValueEquals(nameof(OrderState.InProgress))) return UnsentSection.InProgress;
        }
        return UnsentSection.Other;
    }

    private static UnsentSection Classify(UnsentItem item, TabletOrder? order)
    {
        if (item.Rejection is not null) return UnsentSection.NeedsAttention;
        if (item.Kind == UnsentKind.Call) return UnsentSection.ReadyToSend;
        if (item.Kind == UnsentKind.Order)
        {
            if (order is not null)
            {
                return order.State switch
                {
                    OrderState.ReadyToSend => UnsentSection.ReadyToSend,
                    OrderState.InProgress => UnsentSection.InProgress,
                    _ => UnsentSection.Other
                };
            }
            using JsonDocument body = JsonDocument.Parse(item.Json);
            return Classify(item, body.RootElement);
        }
        return UnsentSection.Other;
    }
}

public sealed partial class UnsentStore
{
    /// <summary><see cref="ReadViews()"/> on a worker thread. It waits for the snapshot store's gate without blocking a thread and
    /// holds it for the whole read, so every shop name and product it looks up comes from one snapshot.</summary>
    public async Task<IReadOnlyList<UnsentView>> ReadViewsAsync(CancellationToken ct = default)
    {
        if (!File.Exists(workspace.UnsentPath)) return [];
        SemaphoreSlim gate = SnapshotStore.GateFor(workspace);
        await gate.WaitAsync(ct);
        try { return await Task.Run(() => ReadViews(gateHeld: true), ct); }
        finally { gate.Release(); }
    }

    // Shop names are looked up in one batch under the snapshot store's gate: taken once here, or already held by the caller.
    public IReadOnlyList<UnsentView> ReadViews() => ReadViews(gateHeld: false);

    private IReadOnlyList<UnsentView> ReadViews(bool gateHeld)
    {
        if (!File.Exists(workspace.UnsentPath)) return [];
        SnapshotStore? snapshot = File.Exists(workspace.SnapshotPath) ? new(workspace) : null;
        IReadOnlySet<Guid> productIds = snapshot?.ReadProductIds() ?? new HashSet<Guid>();
        UnsentItem[] items = Read().OrderBy(item => item.SavedUtc).ThenBy(item => item.Id).ToArray();
        HashSet<Guid> locationIds = [];
        (UnsentItem Item, Guid? LocationId, string? Channel, UnsentSection Section)[] parsed =
            new (UnsentItem, Guid?, string?, UnsentSection)[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            UnsentItem item = items[i];
            using JsonDocument body = JsonDocument.Parse(item.Json);
            JsonElement root = body.RootElement;
            Guid? locationId = root.TryGetProperty("locationId", out JsonElement shop) && shop.ValueKind == JsonValueKind.String
                && shop.TryGetGuid(out Guid id) ? id : null;
            if (locationId is Guid known) locationIds.Add(known);
            string? channel = item.Kind == UnsentKind.Call && root.TryGetProperty("channel", out JsonElement value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            // A recorded Call names its channel as the rep reads it; an older body keeps whatever it held.
            if (Enum.TryParse(channel, out CallChannel recorded)) channel = CallContract.Label(recorded);
            parsed[i] = (item, locationId, channel, UnsentView.Classify(item, root));
        }
        IReadOnlyDictionary<Guid, string>? locationNames = snapshot is null || locationIds.Count == 0
            ? null
            : gateHeld ? snapshot.ReadLocationNamesHeld(locationIds) : snapshot.ReadLocationNames(locationIds);
        UnsentView[] views = new UnsentView[parsed.Length];
        for (int i = 0; i < parsed.Length; i++)
        {
            var (item, locationId, channel, section) = parsed[i];
            string location = locationId is Guid known && locationNames is not null
                && locationNames.TryGetValue(known, out string? name)
                ? name
                : "Shop details unavailable";
            TabletOrder? order = OrderStore.Parse(item);
            if (order is not null && order.Lines.Any(line => line is null || line.Price is null)) order = null;
            views[i] = new UnsentView(item, location, order, channel)
            {
                LocationId = locationId,
                PrecomputedSection = section,
                MissingProductIds = order?.Lines.Where(line => !productIds.Contains(line.ProductId))
                    .Select(line => line.ProductId).ToHashSet() ?? []
            };
        }
        return views;
    }
}
