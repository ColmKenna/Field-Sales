using System.Collections;
using System.Collections.Concurrent;
using FieldSales.Pricing;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Unit")]
public sealed class DeferredPricingTests
{
    private static readonly DateOnly Day = new(2026, 10, 29);

    private sealed class CountingDictionary<TValue>(IReadOnlyDictionary<Guid, TValue> inner)
        : IReadOnlyDictionary<Guid, TValue>
    {
        private readonly ConcurrentDictionary<Guid, int> lookups = new();
        private int totalLookups;

        public int TotalLookups => Volatile.Read(ref totalLookups);
        public int LookupsFor(Guid key) => lookups.GetValueOrDefault(key);

        public TValue this[Guid key] => inner[key];
        public IEnumerable<Guid> Keys => inner.Keys;
        public IEnumerable<TValue> Values => inner.Values;
        public int Count => inner.Count;
        public bool ContainsKey(Guid key) => inner.ContainsKey(key);

        public bool TryGetValue(Guid key, out TValue value)
        {
            Interlocked.Increment(ref totalLookups);
            lookups.AddOrUpdate(key, 1, (_, count) => count + 1);
            return inner.TryGetValue(key, out value!);
        }

        public IEnumerator<KeyValuePair<Guid, TValue>> GetEnumerator() => inner.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void Should_NotResolvePricesUpFront_When_ApplyingLocationPricesAndBuildingPad()
    {
        PadCategory collapsedA = new(Guid.NewGuid(), null, "Alpha");
        PadCategory collapsedB = new(Guid.NewGuid(), null, "Beta");
        List<ProductSearchResult> products = [];
        for (int i = 0; i < 40; i++)
        {
            PadCategory cat = i < 20 ? collapsedA : collapsedB;
            products.Add(new(Guid.NewGuid(), $"C-{i:D3}", $"Item {i:D3}", cat.Name, "Each", 10m + i, cat.Id));
        }

        CountingDictionary<TierOverride> countingOverrides = new(new Dictionary<Guid, TierOverride>
        {
            [products[0].Id] = TierOverride.Fixed(7.50m)
        });
        CountingDictionary<IReadOnlyList<QuantityBreak>> countingBreaks = new(new Dictionary<Guid, IReadOnlyList<QuantityBreak>>());
        LocationPrices prices = new(Day, [new PercentageTier("Tier B", 10m, countingOverrides)], countingBreaks);
        ProductSearchIndex baseIndex = new("gen-1", products, [collapsedA, collapsedB]);

        ProductSearchIndex priced = prices.Apply(baseIndex);
        OrderPad pad = priced.Pad;

        Assert.Equal(40, priced.Count);
        Assert.True(priced.Contains(products[0].Id));
        Assert.Equal(2, pad.Categories.Count);
        Assert.Equal(20, pad.Categories[0].Beneath);
        Assert.Equal(20, pad.Categories[0].Here);
        Assert.Equal(20, pad.Categories[1].Beneath);
        Assert.Equal(20, pad.Categories[1].Here);
        Assert.Equal(0, countingBreaks.TotalLookups);
        Assert.Equal(0, countingOverrides.TotalLookups);

        // Expanding only the first category resolves only its 20 products.
        ProductSearchResult[] expanded = [.. pad.Categories[0].Products];
        Assert.Equal(20, expanded.Length);
        Assert.Equal(20, countingBreaks.TotalLookups);
        Assert.Equal(20, countingOverrides.TotalLookups);
        Assert.Equal(0, countingBreaks.LookupsFor(products[20].Id));
    }

    [Fact]
    public void Should_MatchEagerPricingExactly_When_ReadingViaFindSearchAndPad()
    {
        PadCategory root = new(Guid.NewGuid(), null, "Health");
        PadCategory sub = new(Guid.NewGuid(), root.Id, "Skincare");

        ProductSearchResult regular = new(Guid.NewGuid(), "REG-1", "Aloe Gel", "Health > Skincare", "Each", 10.00m, sub.Id);
        ProductSearchResult fixedOverride = new(Guid.NewGuid(), "FIX-1", "Balm", "Health > Skincare", "Each", 12.50m, sub.Id);
        ProductSearchResult breakAtMin = new(Guid.NewGuid(), "BRK-1", "Cream", "Health > Skincare", "kg", 5.00m, sub.Id, QuantityStep: 0.5m, MinimumQuantity: 2m);
        ProductSearchResult unpriced = new(Guid.NewGuid(), "UNP-1", "Draft Item", "Health", "Each", null, root.Id);
        ProductSearchResult fixedOnUnpriced = new(Guid.NewGuid(), "UNP-2", "Exclusive", "Health", "Each", null, root.Id);

        ProductSearchResult[] all = [regular, fixedOverride, breakAtMin, unpriced, fixedOnUnpriced];
        PadCategory[] categories = [root, sub];

        LocationPrices prices = new(
            Day,
            [new PercentageTier("Tier B", 8m, new Dictionary<Guid, TierOverride>
            {
                [fixedOverride.Id] = TierOverride.Fixed(9.25m),
                [fixedOnUnpriced.Id] = TierOverride.Fixed(6.00m)
            })],
            new Dictionary<Guid, IReadOnlyList<QuantityBreak>>
            {
                [breakAtMin.Id] = [new QuantityBreak(2m, 4.10m)]
            });

        ProductSearchIndex baseIndex = new("gen-1", all, categories);
        ProductSearchIndex deferred = prices.Apply(baseIndex);
        ProductSearchIndex eager = baseIndex.WithPrices(product =>
            product with
            {
                ListPrice = product.ListPrice ?? product.Price,
                Price = prices.Resolve(product, LocationPrices.Smallest(product))?.Winner.Amount
            });

        foreach (ProductSearchResult product in all)
            Assert.Equal(eager.Find(product.Id), deferred.Find(product.Id));
        Assert.Null(deferred.Find(Guid.NewGuid()));

        Assert.Equal(eager.Search("a").Total, deferred.Search("a").Total);
        Assert.Equal(eager.Search("a").Results, deferred.Search("a").Results);

        OrderPadCategory eagerRoot = Assert.Single(eager.Pad.Categories);
        OrderPadCategory deferredRoot = Assert.Single(deferred.Pad.Categories);
        Assert.Equal(eagerRoot.Beneath, deferredRoot.Beneath);
        Assert.Equal(eagerRoot.Here, deferredRoot.Here);
        Assert.Equal(eagerRoot.Products, deferredRoot.Products);

        OrderPadCategory eagerSub = Assert.Single(eagerRoot.Subcategories);
        OrderPadCategory deferredSub = Assert.Single(deferredRoot.Subcategories);
        Assert.Equal(eagerSub.Beneath, deferredSub.Beneath);
        Assert.Equal(eagerSub.Here, deferredSub.Here);
        Assert.Equal(eagerSub.Products, deferredSub.Products);
    }

    [Fact]
    public void Should_CacheResolvedProductsAcrossFindSearchAndPad_When_ReadRepeatedly()
    {
        PadCategory category = new(Guid.NewGuid(), null, "Health");
        ProductSearchResult pricedItem = new(Guid.NewGuid(), "P-1", "Vitamin D", "Health", "Each", 10.00m, category.Id);
        ProductSearchResult unpricedItem = new(Guid.NewGuid(), "P-2", "Vitamin X", "Health", "Each", null, category.Id);

        CountingDictionary<IReadOnlyList<QuantityBreak>> countingBreaks = new(new Dictionary<Guid, IReadOnlyList<QuantityBreak>>());
        LocationPrices prices = new(Day, [new PercentageTier("Tier B", 10m)], countingBreaks);
        ProductSearchIndex index = prices.Apply(new ProductSearchIndex("gen-1", [pricedItem, unpricedItem], [category]));

        ProductSearchResult viaFind1 = index.Find(pricedItem.Id)!;
        ProductSearchResult viaFind2 = index.Find(pricedItem.Id)!;
        ProductSearchResult viaSearch = index.Search("vitamin").Results.Single(p => p.Id == pricedItem.Id);
        ProductSearchResult viaPad = index.Pad.Categories.Single().Products.Single(p => p.Id == pricedItem.Id);

        Assert.Same(viaFind1, viaFind2);
        Assert.Same(viaFind1, viaSearch);
        Assert.Same(viaFind1, viaPad);
        Assert.Equal(1, countingBreaks.LookupsFor(pricedItem.Id));

        // Unpriced items also cache their resolved null-price record without re-invoking PriceResolver.
        ProductSearchResult unpriced1 = index.Find(unpricedItem.Id)!;
        ProductSearchResult unpriced2 = index.Pad.Categories.Single().Products.Single(p => p.Id == unpricedItem.Id);
        Assert.Null(unpriced1.Price);
        Assert.Same(unpriced1, unpriced2);
        Assert.Equal(1, countingBreaks.LookupsFor(unpricedItem.Id));
    }

    [Fact]
    public async Task Should_ReturnIdenticalCachedInstances_When_AccessedConcurrently()
    {
        PadCategory category = new(Guid.NewGuid(), null, "Health");
        ProductSearchResult[] products = [.. Enumerable.Range(0, 100)
            .Select(i => new ProductSearchResult(Guid.NewGuid(), $"C-{i:D3}", $"Product {i:D3}", "Health", "Each", 5.00m + i, category.Id))];
        LocationPrices prices = new(Day, [new PercentageTier("Tier B", 10m)], new Dictionary<Guid, IReadOnlyList<QuantityBreak>>());
        ProductSearchIndex index = prices.Apply(new ProductSearchIndex("gen-1", products, [category]));

        Task<ProductSearchResult[]>[] readers = [.. Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            ProductSearchResult[] results = new ProductSearchResult[products.Length];
            for (int i = 0; i < products.Length; i++)
                results[i] = (i % 3) switch
                {
                    0 => index.Find(products[i].Id)!,
                    1 => index.Pad.Categories[0].Products[i],
                    _ => index.Search(products[i].Code).Results.Single()
                };
            return results;
        }))];

        ProductSearchResult[][] allResults = await Task.WhenAll(readers);
        for (int i = 0; i < products.Length; i++)
        {
            ProductSearchResult canonical = index.Find(products[i].Id)!;
            Assert.Equal(decimal.Round((5.00m + i) * 0.90m, 2, MidpointRounding.AwayFromZero), canonical.Price);
            foreach (ProductSearchResult[] reader in allResults)
                Assert.Same(canonical, reader[i]);
        }
    }

    [Fact]
    public void Should_PreserveKeyChangeDetection_When_WithPricesModifiesKeysOnDeferredIndex()
    {
        PadCategory category = new(Guid.NewGuid(), null, "Health");
        ProductSearchResult alpha = new(Guid.NewGuid(), "A-1", "Alpha", "Health", "Each", 10m, category.Id);
        ProductSearchResult beta = new(Guid.NewGuid(), "B-1", "Beta", "Health", "Each", 10m, category.Id);
        LocationPrices prices = new(Day, [new PercentageTier("Tier B", 10m)], new Dictionary<Guid, IReadOnlyList<QuantityBreak>>());

        ProductSearchIndex deferred = prices.Apply(new ProductSearchIndex("gen-1", [alpha, beta], [category]));
        ProductSearchIndex renamed = deferred.WithPrices(p => p.Id == alpha.Id ? p with { Name = "Omega" } : p);

        Assert.Equal(["Beta", "Omega"], renamed.Pad.Categories.Single().Products.Select(p => p.Name));
        Assert.Equal(9.00m, renamed.Find(alpha.Id)!.Price);
    }
}
