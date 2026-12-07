using FieldSales.Api.Catalogue;
using FieldSales.Api.Pricing;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class TierTermsTests
{
    public static TheoryData<decimal, bool> Percentages => new()
    {
        { -5m, false },
        { 0m, false },
        { 0.01m, true },
        { 8.125m, false },
        { 12.5m, true },
        { 99.99m, true },
        { 100m, false }
    };

    [Theory]
    [MemberData(nameof(Percentages))]
    public void IsValidPercent_RequiresUpToTwoDecimalPlacesBetweenZeroAndOneHundred(decimal percent, bool expected)
    {
        Assert.Equal(expected, TierTerms.IsValidPercent(percent));
    }

    public static TheoryData<decimal, bool> FixedPrices => new()
    {
        { -1m, false },
        { 0m, false },
        { 0.01m, true },
        { 10.50m, true },
        { 10.505m, false },
        { ProductBasePrice.MaximumAmount, true },
        { ProductBasePrice.MaximumAmount + 0.01m, false }
    };

    [Theory]
    [MemberData(nameof(FixedPrices))]
    public void IsValidFixedPrice_RequiresPositiveWholeCentsWithinTheSupportedMaximum(decimal price, bool expected)
    {
        Assert.Equal(expected, TierTerms.IsValidFixedPrice(price));
    }
}
