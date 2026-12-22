using System.Diagnostics.CodeAnalysis;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Api.TabletSync;

public enum CapturedWorkOutcome { Passed, Refused, Held }

/// <summary>What judging an item against the rep's snapshot found: nothing wrong, something the rep's snapshot never gave them
/// (refused), or a price it never offered (the order is received but held for head office).</summary>
public sealed record CapturedWorkVerdict(CapturedWorkOutcome Outcome, string? Detail = null)
{
    public static CapturedWorkVerdict Passed { get; } = new(CapturedWorkOutcome.Passed);
    public static CapturedWorkVerdict Refused(string detail) => new(CapturedWorkOutcome.Refused, detail);
    public static CapturedWorkVerdict Held(string note) => new(CapturedWorkOutcome.Held, note);
}

/// <summary>Judges received work against the snapshot it was captured with (upload snapshot check).</summary>
/// <remarks>Tests that aren't about this check replace it, because their work names no real Location or product.</remarks>
public interface ICapturedWorkCheck
{
    Task<CapturedWorkVerdict> CheckOrderAsync(string repSubject, TabletOrder order, CancellationToken ct);
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords",
        Justification = "Domain term for a sales call; C#-only internal interface.")]
    Task<CapturedWorkVerdict> CheckCallAsync(string repSubject, TabletCall call, CancellationToken ct);
}

/// <summary>Judges work as captured (BR-NEW-006): against the snapshot each order, line and Call names, as it was served to the
/// rep, never against today's territory, catalogue or prices. A Location or product that snapshot didn't hold is refused; a price
/// its pricing couldn't have produced holds the order for head office, so it is never released to the warehouse unseen.</summary>
/// <remarks>A snapshot the server didn't record, or has forgotten, is replaced by one built for the rep as the work arrives: work
/// captured before snapshots were recorded is then judged against what the rep holds now, and naming an unknown snapshot gains
/// nothing.</remarks>
public sealed class CapturedWorkCheck : ICapturedWorkCheck
{
    private const int NamedLines = 5;
    private readonly IServedSnapshotReader served;
    private readonly ServedSnapshotCache cache;
    private readonly Func<string, CancellationToken, Task<TabletSnapshot>> buildFallback;

    public CapturedWorkCheck(ServedSnapshots served, ServedSnapshotCache cache, TabletSnapshotBuilder builder)
        : this(served, cache, builder.BuildAsync)
    {
    }

    internal CapturedWorkCheck(
        IServedSnapshotReader served,
        ServedSnapshotCache cache,
        Func<string, CancellationToken, Task<TabletSnapshot>> buildFallback)
    {
        this.served = served;
        this.cache = cache;
        this.buildFallback = buildFallback;
    }

    public async Task<CapturedWorkVerdict> CheckOrderAsync(string repSubject, TabletOrder order, CancellationToken ct)
    {
        Snapshots snapshots = new(served, cache, buildFallback, repSubject);
        SnapshotView placed = await snapshots.ReadAsync(order.Snapshot.BuiltUtc, ct);
        if (!placed.CustomerOf(order.LocationId, out Guid customerId) || !placed.CustomerOf(order.OrderedById, out _))
            return CapturedWorkVerdict.Refused("The order is for a Location that wasn't in the rep's snapshot.");

        List<string> unoffered = [];
        foreach (OrderLine line in order.Lines)
        {
            // A line added after a Sync names a newer snapshot than its order; either may have supplied it.
            SnapshotView captured = await snapshots.ReadAsync(line.Snapshot.BuiltUtc, ct);
            SnapshotView[] sources = captured == placed ? [placed] : [captured, placed];
            if (!sources.Any(source => source.Holds(line.ProductId)))
                return CapturedWorkVerdict.Refused("An order line names a product that wasn't in the rep's snapshot.");
            SnapshotView[] matching = [.. sources.Where(source => source.Holds(line.ProductId, line.ProductCode, line.Unit))];
            if (matching.Length == 0)
                return CapturedWorkVerdict.Refused("An order line's product code or unit doesn't match the rep's snapshot.");
            if (!matching.Any(source => source.Offers(customerId, line))) unoffered.Add(line.ProductCode);
        }
        return unoffered.Count == 0 ? CapturedWorkVerdict.Passed : CapturedWorkVerdict.Held(HoldNote(unoffered));
    }

    public async Task<CapturedWorkVerdict> CheckCallAsync(string repSubject, TabletCall call, CancellationToken ct)
    {
        SnapshotView snapshot = await new Snapshots(served, cache, buildFallback, repSubject).ReadAsync(call.Snapshot.BuiltUtc, ct);
        return snapshot.CustomerOf(call.LocationId, out _)
            ? CapturedWorkVerdict.Passed
            : CapturedWorkVerdict.Refused("The call is for a Location that wasn't in the rep's snapshot.");
    }

    private static string HoldNote(List<string> codes)
    {
        string named = string.Join(", ", codes.Take(NamedLines));
        string more = codes.Count > NamedLines ? $" and {codes.Count - NamedLines} more" : "";
        return $"The price on {named}{more} isn't one the rep's snapshot offered this shop. "
            + "Check the prices before releasing the order.";
    }

    // The snapshots one item names, each resolved once; the one built now stands in for any the server doesn't hold and is
    // never stored in the shared cache.
    private sealed class Snapshots(
        IServedSnapshotReader served,
        ServedSnapshotCache cache,
        Func<string, CancellationToken, Task<TabletSnapshot>> buildFallback,
        string repSubject)
    {
        private readonly Dictionary<DateTimeOffset, SnapshotView> read = [];
        private SnapshotView? current;

        public async Task<SnapshotView> ReadAsync(DateTimeOffset builtUtc, CancellationToken ct)
        {
            DateTimeOffset utc = builtUtc.ToUniversalTime();
            if (read.TryGetValue(utc, out SnapshotView? known)) return known;
            SnapshotView view = await cache.GetOrLoadAsync(
                    repSubject, utc, token => served.ReadAsync(repSubject, utc, token), ct)
                ?? (current ??= new SnapshotView(ServedSnapshotFacts.From(await buildFallback(repSubject, ct))));
            read[utc] = view;
            return view;
        }
    }
}
