using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Unit")]
public sealed class LocationPricesTests
{
    private static readonly DateOnly Day = new(2026, 10, 29);
    private static readonly OrderSnapshotRef Snapshot = new("1.0", new DateTimeOffset(2026, 10, 29, 8, 0, 0, TimeSpan.Zero));
    private static readonly ProductSearchResult Each = new(Guid.NewGuid(), "P-01", "Soap", "Toiletries", "Each", 2.20m, Guid.NewGuid());
    private static readonly ProductSearchResult Unpriced = new(Guid.NewGuid(), "P-02", "No Price", "Toiletries", "Each", null, Guid.NewGuid());

    private static LocationPrices Prices(params QuantityBreak[] breaks) =>
        new(Day, [], new Dictionary<Guid, IReadOnlyList<QuantityBreak>> { [Each.Id] = breaks });

    private static OrderLine SavedLine(decimal quantity, decimal amount, string kind, string label, string unit = "Each") =>
        new(Guid.NewGuid(), Each.Id, Each.Code, Each.Name, quantity, unit, new OrderLinePrice(amount, kind, label, []), Snapshot);

    [Fact]
    public void Should_ReturnPrompt_When_SavedLineMatchesCurrentQuote()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine savedLine = SavedLine(8m, 2.20m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel);

        string? prompt = prices.BreakPrompt(Each, 8m, savedLine);

        Assert.Equal("2 more for €2.00 each — save €2.00 on 10", prompt);
    }

    [Fact]
    public void Should_SuppressBreakPrompt_When_SavedLineUnitDiffers()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine savedLine = SavedLine(8m, 2.20m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, unit: "kg");

        Assert.Null(prices.BreakPrompt(Each, 8m, savedLine));
    }

    [Fact]
    public void Should_SuppressBreakPrompt_When_SavedLineQuantityIsZeroOrNegative()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine savedLine = SavedLine(0m, 2.20m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel);

        Assert.Null(prices.BreakPrompt(Each, 8m, savedLine));
    }

    [Fact]
    public void Should_SuppressBreakPrompt_When_SavedLinePriceHasDrifted()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine savedLine = SavedLine(8m, 2.50m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel);

        Assert.Null(prices.BreakPrompt(Each, 8m, savedLine));
    }

    [Fact]
    public void Should_SuppressBreakPrompt_When_ProductHasNoBreaksOrQuantityExceedsHighestBreak()
    {
        LocationPrices empty = LocationPrices.None;
        LocationPrices withBreak = Prices(new QuantityBreak(10m, 2.00m));

        Assert.Null(empty.BreakPrompt(Each, 8m));
        Assert.Null(withBreak.BreakPrompt(Each, 10m));
        Assert.Null(withBreak.BreakPrompt(Unpriced, 8m));
    }

    [Fact]
    public void Should_ReturnBreakPrice_When_QuantityEditCrossesIntoABreak()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine line = SavedLine(5m, 2.20m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel);

        ResolvedPrice? updated = prices.PriceAfterQuantityChange(line, 2.20m, 10m);

        Assert.NotNull(updated);
        Assert.Equal(PriceKinds.Break, updated.Winner.Kind);
        Assert.Equal(2.00m, updated.Winner.Amount);
    }

    [Fact]
    public void Should_ReturnListPrice_When_QuantityEditDropsBelowBreak()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        ResolvedPrice breakQuote = prices.Resolve(Each, 10m)!;
        OrderLine line = SavedLine(10m, breakQuote.Winner.Amount, breakQuote.Winner.Kind, breakQuote.Winner.Label);

        ResolvedPrice? updated = prices.PriceAfterQuantityChange(line, 2.20m, 5m);

        Assert.NotNull(updated);
        Assert.Equal(PriceKinds.List, updated.Winner.Kind);
        Assert.Equal(2.20m, updated.Winner.Amount);
    }

    [Fact]
    public void Should_ReturnNull_When_QuantityEditDoesNotCrossAnyBreak()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine line = SavedLine(5m, 2.20m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel);

        Assert.Null(prices.PriceAfterQuantityChange(line, 2.20m, 8m));
    }

    [Fact]
    public void Should_ReturnNull_When_OriginalLinePriceHasDriftedFromCurrentQuote()
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine driftedLine = SavedLine(5m, 1.99m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel);

        Assert.Null(prices.PriceAfterQuantityChange(driftedLine, 2.20m, 10m));
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, 5)]
    [InlineData(0, 10)]
    public void Should_ReturnNull_When_QuantityIsZeroOrUnchanged(decimal originalQty, decimal newQty)
    {
        LocationPrices prices = Prices(new QuantityBreak(10m, 2.00m));
        OrderLine line = SavedLine(originalQty, 2.20m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel);

        Assert.Null(prices.PriceAfterQuantityChange(line, 2.20m, newQty));
    }
}
