using FieldSales.Api.Catalogue;
using FieldSales.Quantities;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class QuantityBreakRulesTests
{
    public static TheoryData<string, decimal?, string> InvalidThresholds => new()
    {
        { "Each", null, "Enter the quantity the break starts from." },
        { "Each", 10.5m, "Enter a whole number." },
        { "Each", 1m, "A break starts above the smallest quantity you can order (1)." },
        { "Each", 0m, "A break starts above the smallest quantity you can order (1)." },
        { "kg", 12.3m, "Enter multiples of 0.5 kg" },
        { "kg", 1m, "A break starts above the smallest quantity you can order (1 kg)." },
        { "kg", 0.5m, "A break starts above the smallest quantity you can order (1 kg)." }
    };

    [Theory]
    [MemberData(nameof(InvalidThresholds))]
    public void Should_ReportThresholdError_When_QuantityCannotStartABreak(string unit, decimal? threshold, string message)
    {
        var errors = QuantityBreakRules.Validate(Rules(unit), [new(threshold, 2m)]);

        var error = Assert.Single(errors);
        Assert.Equal("Breaks[0].FromQuantity", error.Key);
        Assert.Equal(message, Assert.Single(error.Value));
    }

    [Fact]
    public void Should_AcceptBreaks_When_QuantitiesAreDistinctAndOnStepAboveMinimum()
    {
        var errors = QuantityBreakRules.Validate(Rules("kg"), [new(1.5m, 4.50m), new(12.5m, 4m)]);

        Assert.Empty(errors);
    }

    [Fact]
    public void Should_FlagSecondRow_When_ThresholdIsRepeated()
    {
        var errors = QuantityBreakRules.Validate(Rules("Each"), [new(10m, 2m), new(10m, 1.50m)]);

        var error = Assert.Single(errors);
        Assert.Equal("Breaks[1].FromQuantity", error.Key);
        Assert.Equal("Each break needs its own quantity.", Assert.Single(error.Value));
    }

    public static TheoryData<decimal?> InvalidPrices => new() { null, 0m, -1m, 2.005m };

    [Theory]
    [MemberData(nameof(InvalidPrices))]
    public void Should_ReportPriceError_When_BreakPriceIsInvalid(decimal? price)
    {
        var errors = QuantityBreakRules.Validate(Rules("Each"), [new(10m, price)]);

        var error = Assert.Single(errors);
        Assert.Equal("Breaks[0].Price", error.Key);
        Assert.Equal("Enter a price more than €0.00, to the cent.", Assert.Single(error.Value));
    }

    private static QuantityRules Rules(string unit)
    {
        Assert.True(QuantityRules.TryCreate(unit, unit == "kg" ? 0.5m : null, 1m, out var rules, out _));
        return rules!;
    }
}
