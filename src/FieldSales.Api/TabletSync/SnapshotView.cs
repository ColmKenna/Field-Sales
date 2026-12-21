using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Api.TabletSync;

/// <summary>Immutable indexed view of one served snapshot's facts. Location-to-customer lookup builds eagerly for call and order
/// checks, while product and pricing indexes initialize lazily on the first order check with thread-safe publication.</summary>
internal sealed class SnapshotView
{
    private readonly DateOnly day;
    private readonly Dictionary<Guid, Guid> customers;
    private readonly Lazy<PricingIndex> pricing;

    public SnapshotView(ServedSnapshotFacts facts)
    {
        day = facts.BuildDate;
        customers = facts.Locations.ToDictionary(location => location.Id, location => location.CustomerId);
        Weight = ComputeWeight(facts);
        pricing = new Lazy<PricingIndex>(() => PricingIndex.Build(facts), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Item-count weight used to bound memory cache occupancy.</summary>
    public long Weight { get; }

    /// <summary>Whether the lazy product and pricing indexes have been materialized.</summary>
    internal bool IsPricingInitialized => pricing.IsValueCreated;

    public bool CustomerOf(Guid locationId, out Guid customerId) => customers.TryGetValue(locationId, out customerId);

    public bool Holds(Guid productId) => pricing.Value.Products.ContainsKey(productId);

    public bool Holds(Guid productId, string productCode, string unit) =>
        pricing.Value.Products.TryGetValue(productId, out ServedProduct? product)
        && string.Equals(product.Code, productCode, StringComparison.Ordinal)
        && string.Equals(product.Unit, unit, StringComparison.Ordinal);

    // Whether the engine, given this snapshot's pricing, offers the line's price at its quantity under any list price the
    // snapshot holds for the product, or at a break the quantity reaches. The tablet keeps a captured price when more is
    // added to a line (WI-064 D6), so a lower break than the one now reached still counts.
    public bool Offers(Guid customerId, OrderLine line)
    {
        PricingIndex index = pricing.Value;
        if (!index.Products.TryGetValue(line.ProductId, out ServedProduct? product)) return false;
        index.Breaks.TryGetValue(line.ProductId, out IReadOnlyList<QuantityBreak>? productBreaks);
        if (productBreaks?.Any(entry => entry.FromQuantity <= line.Quantity && entry.Price == line.Price.Amount) == true) return true;
        PriceTier[] held = [.. index.TiersByCustomer[customerId]];
        decimal?[] lists = [null, .. index.ListPrices[line.ProductId].Distinct().Select(amount => (decimal?)amount)];
        return lists.Any(list => PriceResolver.Resolve(
                new PricedProduct(line.ProductId, product.Unit, list is decimal amount ? [new DatedPrice(day, amount)] : [], productBreaks),
                held, line.Quantity, day)
            ?.Candidates.Any(candidate => candidate.Amount == line.Price.Amount) == true);
    }

    private static long ComputeWeight(ServedSnapshotFacts facts)
    {
        long count = (long)facts.Locations.Count
            + (facts.ServedProducts?.Count ?? 0)
            + facts.BasePrices.Count
            + facts.PriceTiers.Count
            + facts.PriceTierTerms.Count
            + facts.CustomerTiers.Count
            + facts.QuantityBreaks.Count;
        return Math.Max(1L, count);
    }

    private sealed class PricingIndex
    {
        public Dictionary<Guid, ServedProduct> Products { get; }
        public ILookup<Guid, decimal> ListPrices { get; }
        public Dictionary<Guid, IReadOnlyList<QuantityBreak>> Breaks { get; }
        public ILookup<Guid, PriceTier> TiersByCustomer { get; }

        private PricingIndex(
            Dictionary<Guid, ServedProduct> products,
            ILookup<Guid, decimal> listPrices,
            Dictionary<Guid, IReadOnlyList<QuantityBreak>> breaks,
            ILookup<Guid, PriceTier> tiersByCustomer)
        {
            Products = products;
            ListPrices = listPrices;
            Breaks = breaks;
            TiersByCustomer = tiersByCustomer;
        }

        public static PricingIndex Build(ServedSnapshotFacts facts)
        {
            Dictionary<Guid, ServedProduct> products = (facts.ServedProducts ?? []).ToDictionary(product => product.Id);
            ILookup<Guid, decimal> listPrices = facts.BasePrices.ToLookup(price => price.ProductId, price => price.Amount);
            Dictionary<Guid, IReadOnlyList<QuantityBreak>> breaks = facts.QuantityBreaks
                .GroupBy(entry => entry.ProductId)
                .ToDictionary(group => group.Key,
                    group => (IReadOnlyList<QuantityBreak>)[.. group.Select(entry => new QuantityBreak(entry.FromQuantity, entry.Price))]);
            Dictionary<Guid, PriceTier> tiers = Tiers(facts);
            ILookup<Guid, PriceTier> tiersByCustomer = facts.CustomerTiers
                .Where(held => tiers.ContainsKey(held.TierId))
                .ToLookup(held => held.CustomerId, held => tiers[held.TierId]);
            return new PricingIndex(products, listPrices, breaks, tiersByCustomer);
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
