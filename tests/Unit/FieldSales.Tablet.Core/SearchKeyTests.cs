using System.Globalization;
using System.Text;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>The keys search and the Order Pad sort by: built once per product, kept when a shop's prices are applied.</summary>
[Trait("Category", "Unit")]
public sealed class SearchKeyTests
{
    // The folding before it was made allocation-free, kept here as the reference it must still match.
    private static string Reference(string value)
    {
        StringBuilder result = new();
        foreach (Rune rune in value.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) continue;
            result.Append(rune.Value is 0x2018 or 0x2019 ? "'" : Rune.ToUpperInvariant(rune).ToString());
        }
        return result.ToString();
    }

    [Theory]
    [InlineData("vitamin-d3")]
    [InlineData("Ó'Súilleabháin’s")]
    [InlineData("Crème‘brûlée’")]
    [InlineData("Straße")]
    [InlineData("istanbul-İıI")]
    [InlineData("e\u0301\u20DD")]
    [InlineData("SPF\U0001D7D1\U0001D7CE")]
    [InlineData("ﬁve½")]
    public void Should_FoldAsBefore_When_ATermIsNormalized(string word)
    {
        Assert.Equal([Reference(word)], ProductSearchIndex.Terms(word));
    }

    private static ProductSearchResult Product(string name, string code, Guid category, decimal price) =>
        new(Guid.NewGuid(), code, name, "Health", "Each", price, category);

    [Fact]
    public void Should_KeepTheOrderAndBuildTheSamePad_When_AShopsPricesAreApplied()
    {
        PadCategory health = new(Guid.NewGuid(), null, "Health");
        ProductSearchResult[] products = [Product("Zinc", "Z-1", health.Id, 5m), Product("Árnica gel", "A-2", health.Id, 7m),
            Product("arnica cream", "A-1", health.Id, 6m), Product("Échinacea", "E-1", health.Id, 9m)];
        ProductSearchIndex index = new("g", products, [health]);

        ProductSearchIndex priced = index.WithPrices(product => product with { Price = product.Price - 1m });
        ProductSearchIndex fresh = new("g", products.Select(product => product with { Price = product.Price - 1m }), [health]);

        Assert.Equal(fresh.Search("a").Results, priced.Search("a").Results);
        Assert.Equal(fresh.Pad.Categories.Single().Products, priced.Pad.Categories.Single().Products);
        Assert.Equal(["ARNICA CREAM", "ÁRNICA GEL", "ÉCHINACEA", "ZINC"],
            priced.Pad.Categories.Single().Products.Select(product => product.Name.ToUpperInvariant()));
    }

    [Fact]
    public void Should_SortByTheNewNames_When_ThePriceChangeRenamesAProduct()
    {
        PadCategory health = new(Guid.NewGuid(), null, "Health");
        ProductSearchIndex index = new("g", [Product("Alpha", "A", health.Id, 1m), Product("Beta", "B", health.Id, 1m)], [health]);

        ProductSearchIndex renamed = index.WithPrices(product => product.Name == "Alpha" ? product with { Name = "Omega" } : product);

        Assert.Equal(["Beta", "Omega"], renamed.Pad.Categories.Single().Products.Select(product => product.Name));
        Assert.Equal(["Omega"], renamed.Search("omega").Results.Select(product => product.Name));
    }
}
