using System.Globalization;
using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
using FieldSales.Quantities;

namespace FieldSales.Tablet.Core;

/// <summary>What a shop pays, offline (WI-064 D2): the tiers its customer holds and every product's quantity breaks, from the active
/// snapshot, on the price day. Every price on the tablet comes through <see cref="PriceResolver"/> here; there is no second rule.</summary>
public sealed class LocationPrices
{
    private readonly IReadOnlyList<PriceTier> tiers;
    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<QuantityBreak>> breaks;

    public LocationPrices(DateOnly day, IReadOnlyList<PriceTier> tiers, IReadOnlyDictionary<Guid, IReadOnlyList<QuantityBreak>> breaks)
    {
        Day = day;
        this.tiers = tiers;
        this.breaks = breaks;
    }

    /// <summary>No tiers and no breaks: every product at its list price, as before customer pricing.</summary>
    public static LocationPrices None { get; } = new(default, [], new Dictionary<Guid, IReadOnlyList<QuantityBreak>>());

    /// <summary>The business day the prices are for.</summary>
    public DateOnly Day { get; }

    /// <summary>The engine's answer for <paramref name="quantity"/> (in the product's unit) of a product whose list price on the day
    /// is <paramref name="listPrice"/>; null when nothing prices it.</summary>
    public ResolvedPrice? Resolve(Guid productId, string unit, decimal? listPrice, decimal quantity) =>
        PriceResolver.Resolve(new PricedProduct(productId, unit, listPrice is decimal list ? [new DatedPrice(Day, list)] : [],
            breaks.TryGetValue(productId, out IReadOnlyList<QuantityBreak>? reached) ? reached : null), tiers, quantity, Day);

    /// <summary>The engine's answer for <paramref name="quantity"/> of a product from the index.</summary>
    public ResolvedPrice? Resolve(ProductSearchResult product, decimal quantity) =>
        Resolve(product.Id, product.Unit, product.ListPrice ?? product.Price, quantity);

    /// <summary>What the customer would save at the next reachable break, using the shop's resolved prices.</summary>
    public string? BreakPrompt(ProductSearchResult product, decimal quantity, OrderLine? savedLine = null)
    {
        if (!breaks.TryGetValue(product.Id, out IReadOnlyList<QuantityBreak>? productBreaks)
            || !QuantityRules.TryCreate(product.Unit, product.QuantityStep, product.MinimumQuantity, out QuantityRules? rules, out _)
            || !rules.ValidateOrder(quantity).IsValid)
            return null;

        QuantityBreak? next = productBreaks.Where(entry => entry.FromQuantity > quantity).MinBy(entry => entry.FromQuantity);
        if (next is null || next.FromQuantity > 3m * quantity || !rules.ValidateOrder(next.FromQuantity).IsValid
            || Resolve(product, quantity) is not { } currentPrice)
            return null;

        if (savedLine is not null && (savedLine.Unit != product.Unit || savedLine.Quantity <= 0m || !MatchesCaptured(savedLine,
                savedLine.Quantity == quantity ? currentPrice : Resolve(product, savedLine.Quantity))))
            return null;

        if (Resolve(product, next.FromQuantity) is not { } nextPrice || nextPrice.Winner.Amount >= currentPrice.Winner.Amount)
            return null;

        decimal threshold = next.FromQuantity;
        decimal savings = Money.LineValue(currentPrice.Winner.Amount, threshold) - Money.LineValue(nextPrice.Winner.Amount, threshold);
        if (savings <= 0m)
            return null;

        bool each = string.Equals(product.Unit, "Each", StringComparison.OrdinalIgnoreCase);
        string unit = each ? "" : $" {product.Unit}";
        string more = (threshold - quantity).ToString("0.######", CultureInfo.InvariantCulture);
        string target = threshold.ToString("0.######", CultureInfo.InvariantCulture);
        string price = LinePriceText.Money(nextPrice.Winner.Amount, product.Unit) + (each ? " each" : "");
        return $"{more}{unit} more for {price} — save {LinePriceText.Money(savings, "Each")} on {target}{unit}";
    }

    /// <summary>A new price to capture when a valid quantity edit changes the applicable break and the original quote still matches.</summary>
    public ResolvedPrice? PriceAfterQuantityChange(OrderLine line, decimal? listPrice, decimal quantity)
    {
        decimal lower = Math.Min(line.Quantity, quantity);
        decimal upper = Math.Max(line.Quantity, quantity);
        if (lower <= 0m || lower == upper
            || !breaks.TryGetValue(line.ProductId, out IReadOnlyList<QuantityBreak>? productBreaks)
            || !productBreaks.Any(entry => entry.FromQuantity > lower && entry.FromQuantity <= upper))
            return null;

        ResolvedPrice? original = Resolve(line.ProductId, line.Unit, listPrice, line.Quantity);
        if (!MatchesCaptured(line, original)
            || Resolve(line.ProductId, line.Unit, listPrice, quantity) is not { } changed
            || CapturedSource(changed.Winner) == (line.Price.Kind, line.Price.Label))
            return null;

        return line.Price.Kind == PriceKinds.Break || changed.Winner.Kind == PriceKinds.Break ? changed : null;
    }

    private static bool MatchesCaptured(OrderLine line, ResolvedPrice? quote) =>
        quote is not null && quote.Winner.Amount == line.Price.Amount
            && CapturedSource(quote.Winner) == (line.Price.Kind, line.Price.Label);

    internal static (string Kind, string Label) CapturedSource(PriceCandidate candidate) => candidate.Kind == PriceKinds.List
        ? (OrderContract.BasePriceKind, OrderContract.BasePriceLabel)
        : (candidate.Kind, candidate.Label);

    /// <summary>The smallest quantity the product can be ordered in: 1 for Each, its minimum for a measure (D3).</summary>
    public static decimal Smallest(ProductSearchResult product) => product.MinimumQuantity ?? 1m;

    /// <summary>The index with each product's price for this shop at its smallest orderable quantity (D3), keeping its list price.
    /// A product nothing prices has no price, so it can't be ordered.</summary>
    public ProductSearchIndex Apply(ProductSearchIndex index) => index.WithDeferredPrices(Price);

    private ProductSearchResult Price(ProductSearchResult product) =>
        product with { ListPrice = product.ListPrice ?? product.Price, Price = Resolve(product, Smallest(product))?.Winner.Amount };
}
