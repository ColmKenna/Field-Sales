using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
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
    Task<CapturedWorkVerdict> CheckCallAsync(string repSubject, TabletCall call, CancellationToken ct);
}

/// <summary>Judges work as captured (BR-NEW-006): against the snapshot each order, line and Call names, as it was served to the
/// rep, never against today's territory, catalogue or prices. A Location or product that snapshot didn't hold is refused; a price
/// its pricing couldn't have produced holds the order for head office, so it is never released to the warehouse unseen.</summary>
/// <remarks>A snapshot the server didn't record, or has forgotten, is replaced by one built for the rep as the work arrives: work
/// captured before snapshots were recorded is then judged against what the rep holds now, and naming an unknown snapshot gains
/// nothing.</remarks>
public sealed class CapturedWorkCheck(ServedSnapshots served, TabletSnapshotBuilder builder) : ICapturedWorkCheck
{
    private const int NamedLines = 5;

    public async Task<CapturedWorkVerdict> CheckOrderAsync(string repSubject, TabletOrder order, CancellationToken ct)
    {
        Snapshots snapshots = new(served, builder, repSubject);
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
        SnapshotView snapshot = await new Snapshots(served, builder, repSubject).ReadAsync(call.Snapshot.BuiltUtc, ct);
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

    // The snapshots one item names, each read once; the one built now stands in for any the server doesn't hold.
    private sealed class Snapshots(ServedSnapshots served, TabletSnapshotBuilder builder, string repSubject)
    {
        private readonly Dictionary<DateTimeOffset, SnapshotView> read = [];
        private ServedSnapshotFacts? currentFacts;
        private SnapshotView? current;

        public async Task<SnapshotView> ReadAsync(DateTimeOffset builtUtc, CancellationToken ct)
        {
            if (read.TryGetValue(builtUtc, out SnapshotView? known)) return known;
            SnapshotView view;
            if (await served.ReadAsync(repSubject, builtUtc, ct) is { } facts)
            {
                if (facts.ServedProducts is null)
                {
                    // Legacy served snapshot rows recorded only product GUIDs; look up canonical Code and Unit from the rep's
                    // current snapshot for products that were in the legacy snapshot, failing closed if missing or mismatched.
                    ServedSnapshotFacts fallback = await CurrentFactsAsync(ct);
                    Dictionary<Guid, ServedProduct> currentById = (fallback.ServedProducts ?? []).ToDictionary(product => product.Id);
                    ServedProduct[] resolved = [.. (facts.Products ?? []).Where(currentById.ContainsKey).Select(id => currentById[id])];
                    view = new SnapshotView(facts with { ServedProducts = resolved });
                }
                else
                {
                    view = new SnapshotView(facts);
                }
            }
            else
            {
                view = current ??= new SnapshotView(await CurrentFactsAsync(ct));
            }
            read[builtUtc] = view;
            return view;
        }

        private async Task<ServedSnapshotFacts> CurrentFactsAsync(CancellationToken ct) =>
            currentFacts ??= ServedSnapshotFacts.From(await builder.BuildAsync(repSubject, ct));
    }

    // One snapshot's facts, indexed for the checks.
    private sealed class SnapshotView
    {
        private readonly DateOnly day;
        private readonly Dictionary<Guid, Guid> customers;
        private readonly Dictionary<Guid, ServedProduct> products;
        private readonly ILookup<Guid, decimal> listPrices;
        private readonly Dictionary<Guid, IReadOnlyList<QuantityBreak>> breaks;
        private readonly ILookup<Guid, PriceTier> tiersByCustomer;

        public SnapshotView(ServedSnapshotFacts facts)
        {
            day = facts.BuildDate;
            customers = facts.Locations.ToDictionary(location => location.Id, location => location.CustomerId);
            products = (facts.ServedProducts ?? []).ToDictionary(product => product.Id);
            listPrices = facts.BasePrices.ToLookup(price => price.ProductId, price => price.Amount);
            breaks = facts.QuantityBreaks.GroupBy(entry => entry.ProductId).ToDictionary(group => group.Key,
                group => (IReadOnlyList<QuantityBreak>)[.. group.Select(entry => new QuantityBreak(entry.FromQuantity, entry.Price))]);
            Dictionary<Guid, PriceTier> tiers = Tiers(facts);
            tiersByCustomer = facts.CustomerTiers.Where(held => tiers.ContainsKey(held.TierId))
                .ToLookup(held => held.CustomerId, held => tiers[held.TierId]);
        }

        public bool CustomerOf(Guid locationId, out Guid customerId) => customers.TryGetValue(locationId, out customerId);

        public bool Holds(Guid productId) => products.ContainsKey(productId);

        public bool Holds(Guid productId, string productCode, string unit) =>
            products.TryGetValue(productId, out ServedProduct? product)
            && string.Equals(product.Code, productCode, StringComparison.Ordinal)
            && string.Equals(product.Unit, unit, StringComparison.Ordinal);

        // Whether the engine, given this snapshot's pricing, offers the line's price at its quantity under any list price the
        // snapshot holds for the product, or at a break the quantity reaches. The tablet keeps a captured price when more is
        // added to a line (WI-064 D6), so a lower break than the one now reached still counts.
        public bool Offers(Guid customerId, OrderLine line)
        {
            if (!products.TryGetValue(line.ProductId, out ServedProduct? product)) return false;
            breaks.TryGetValue(line.ProductId, out IReadOnlyList<QuantityBreak>? productBreaks);
            if (productBreaks?.Any(entry => entry.FromQuantity <= line.Quantity && entry.Price == line.Price.Amount) == true) return true;
            PriceTier[] held = [.. tiersByCustomer[customerId]];
            decimal?[] lists = [null, .. listPrices[line.ProductId].Distinct().Select(amount => (decimal?)amount)];
            return lists.Any(list => PriceResolver.Resolve(
                    new PricedProduct(line.ProductId, product.Unit, list is decimal amount ? [new DatedPrice(day, amount)] : [], productBreaks),
                    held, line.Quantity, day)
                ?.Candidates.Any(candidate => candidate.Amount == line.Price.Amount) == true);
        }

        // The same reading of the snapshot's tiers as the tablet's (SnapshotStore.ReadLocationPrices).
        private static Dictionary<Guid, PriceTier> Tiers(ServedSnapshotFacts facts)
        {
            ILookup<Guid, SnapshotPriceTierTerm> terms = facts.PriceTierTerms.ToLookup(term => term.TierId);
            return facts.PriceTiers.ToDictionary(tier => tier.Id, tier => tier.Shape == SnapshotTierShapes.PriceList
                ? (PriceTier)new PriceListTier(tier.Name, terms[tier.Id].Where(term => term.FixedPrice is not null)
                    .ToDictionary(term => term.ProductId, term => term.FixedPrice!.Value))
                : new PercentageTier(tier.Name, tier.PercentOff ?? 0m,
                    terms[tier.Id].ToDictionary(term => term.ProductId, term => new TierOverride(term.PercentOff, term.FixedPrice))));
        }
    }
}
