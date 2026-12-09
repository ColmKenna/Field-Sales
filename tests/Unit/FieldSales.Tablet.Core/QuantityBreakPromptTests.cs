using FieldSales.Pricing;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Unit")]
public sealed class QuantityBreakPromptTests
{
    private static readonly ProductSearchResult Each = new(Guid.NewGuid(), "P-01", "Soap", "Toiletries", "Each", 2.20m, Guid.NewGuid());
    private static readonly ProductSearchResult Tea = new(Guid.NewGuid(), "P-02", "Loose tea", "Food", "kg", 4.80m, Guid.NewGuid(), 0.5m, 1m);

    [Theory]
    [InlineData(8, "2 more for €2.00 each — save €2.00 on 10")]
    [InlineData(9, "1 more for €2.00 each — save €2.00 on 10")]
    [InlineData(10, "20 more for €1.80 each — save €6.00 on 30")]
    public void Should_ShowSavingsAtTheNextBreak_When_TheBreakIsWithinReach(int quantity, string expected)
    {
        LocationPrices prices = Prices(Each, [new(30m, 1.80m), new(10m, 2.00m)]);

        Assert.Equal(expected, prices.BreakPrompt(Each, quantity));
    }

    [Fact]
    public void Should_ShowSavingsPerKg_When_TheMeasuredBreakIsWithinReach()
    {
        LocationPrices prices = Prices(Tea, [new(10m, 4.00m)]);

        Assert.Equal("2 kg more for €4.00 per kg — save €8.00 on 10 kg", prices.BreakPrompt(Tea, 8m));
    }

    [Fact]
    public void Should_ShowNoPrompt_When_TheFirstBreakIsTooFarAway()
    {
        LocationPrices prices = Prices(Each, [new(30m, 1.80m)]);

        Assert.Null(prices.BreakPrompt(Each, 2m));
    }

    [Fact]
    public void Should_ShowNoPrompt_When_TheTierBeatsAllBreaks()
    {
        PriceListTier tier = new("Tier B", new Dictionary<Guid, decimal> { [Each.Id] = 1.50m });
        LocationPrices prices = Prices(Each, [new(10m, 2.00m), new(30m, 1.80m)], [tier]);

        Assert.Null(prices.BreakPrompt(Each, 10m));
    }

    private static LocationPrices Prices(ProductSearchResult product, IReadOnlyList<QuantityBreak> breaks, IReadOnlyList<PriceTier>? tiers = null) =>
        new(new DateOnly(2026, 10, 29), tiers ?? [], new Dictionary<Guid, IReadOnlyList<QuantityBreak>> { [product.Id] = breaks });
}
