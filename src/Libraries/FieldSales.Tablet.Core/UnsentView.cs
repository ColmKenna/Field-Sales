using System.Text.Json;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core;

public enum UnsentSection { NeedsAttention, ReadyToSend, InProgress, Other }

/// <summary>The captured work T-01 can name and review, without exposing its raw JSON or server response.</summary>
public sealed record UnsentView(UnsentItem Item, string LocationName, TabletOrder? Order, string? CallChannel)
{
    public IReadOnlySet<Guid> MissingProductIds { get; init; } = new HashSet<Guid>();
    /// <summary>The shop the item is for, when its body names one (a Call's page is reached through it, T-5.6.1).</summary>
    public Guid? LocationId { get; init; }
    public string KindLabel => Item.Kind == UnsentKind.ScheduleChange ? "Schedule change" : Item.Kind.ToString();
    public UnsentSection Section
    {
        get
        {
            if (Item.Rejection is not null) return UnsentSection.NeedsAttention;
            if (Item.Kind == UnsentKind.Call) return UnsentSection.ReadyToSend;
            if (Item.Kind == UnsentKind.Order)
            {
                return UnsentPayloadState.ReadOrderState(Item.Json) switch
                {
                    OrderState.ReadyToSend => UnsentSection.ReadyToSend,
                    OrderState.InProgress => UnsentSection.InProgress,
                    _ => UnsentSection.Other
                };
            }
            return UnsentSection.Other;
        }
    }

    public bool CanMarkReady => Item.Kind == UnsentKind.Order && Order is { Lines.Count: > 0 } order
        && (Item.Rejection is null ? order.State == OrderState.InProgress : order.State == OrderState.ReadyToSend);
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

    private readonly record struct ParsedUnsentItem(UnsentItem Item, Guid? LocationId, string? Channel);

    private IReadOnlyList<UnsentView> ReadViews(bool gateHeld)
    {
        if (!File.Exists(workspace.UnsentPath)) return [];
        SnapshotStore? snapshot = File.Exists(workspace.SnapshotPath) ? new(workspace) : null;
        IReadOnlySet<Guid> productIds = snapshot?.ReadProductIds() ?? new HashSet<Guid>();
        UnsentItem[] items = [.. Read().OrderBy(item => item.SavedUtc).ThenBy(item => item.Id)];
        ParsedUnsentItem[] parsed = Array.ConvertAll(items, ExtractMetadata);
        HashSet<Guid> locationIds = [.. parsed.Where(entry => entry.LocationId.HasValue).Select(entry => entry.LocationId!.Value)];
        IReadOnlyDictionary<Guid, string>? locationNames = ReadLocationNames(snapshot, locationIds, gateHeld);
        return Array.ConvertAll(parsed, entry => MaterializeView(entry, locationNames, productIds));
    }

    private static ParsedUnsentItem ExtractMetadata(UnsentItem item)
    {
        using JsonDocument body = JsonDocument.Parse(item.Json);
        JsonElement root = body.RootElement;
        Guid? locationId = root.TryGetProperty("locationId", out JsonElement shop) && shop.ValueKind == JsonValueKind.String
            && shop.TryGetGuid(out Guid id) ? id : null;
        string? channel = item.Kind == UnsentKind.Call && root.TryGetProperty("channel", out JsonElement value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        // A recorded Call names its channel as the rep reads it; an older body keeps whatever it held.
        if (Enum.TryParse(channel, out CallChannel recorded)) channel = CallContract.Label(recorded);
        return new(item, locationId, channel);
    }

    private static IReadOnlyDictionary<Guid, string>? ReadLocationNames(
        SnapshotStore? snapshot, HashSet<Guid> locationIds, bool gateHeld) =>
        snapshot is null || locationIds.Count == 0 ? null
        : gateHeld ? snapshot.ReadLocationNamesHeld(locationIds)
        : snapshot.ReadLocationNames(locationIds);

    private static UnsentView MaterializeView(
        ParsedUnsentItem parsed, IReadOnlyDictionary<Guid, string>? locationNames, IReadOnlySet<Guid> productIds)
    {
        string location = parsed.LocationId is Guid known && locationNames is not null
            && locationNames.TryGetValue(known, out string? name)
            ? name
            : "Shop details unavailable";
        TabletOrder? order = OrderStore.Parse(parsed.Item);
        if (order is not null && order.Lines.Any(line => line is null || line.Price is null)) order = null;
        return new(parsed.Item, location, order, parsed.Channel)
        {
            LocationId = parsed.LocationId,
            MissingProductIds = order?.Lines.Where(line => !productIds.Contains(line.ProductId))
                .Select(line => line.ProductId).ToHashSet() ?? []
        };
    }
}
