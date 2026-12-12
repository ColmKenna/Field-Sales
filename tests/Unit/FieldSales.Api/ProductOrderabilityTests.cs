using FieldSales.Catalogue.Contracts;
using static FieldSales.Catalogue.Contracts.ProductAvailabilityState;

namespace FieldSales.Api.Tests;

/// <summary>WI-076 (T-8.1.1, criterion 6): the one "orderable, and why not" answer across all five states and the range rule,
/// so Discontinuing, Run-out (E10) and Ranges (E9) slot in without changing its callers.</summary>
[Trait("Category", "Unit")]
public sealed class ProductOrderabilityTests
{
    private static readonly DateOnly Today = new(2026, 10, 1);

    public static TheoryData<ProductAvailabilityFacts, bool, NotOrderableReason?, OrderCaveat, string> Cases => new()
    {
        { new(Active), true, null, OrderCaveat.None, "Active" },
        { new(Active, Ranges: RangeStanding.InActiveRange), true, null, OrderCaveat.None, "Active" },
        { new(TemporarilyUnavailable, new DateOnly(2026, 10, 25)), false, NotOrderableReason.TemporarilyUnavailable, OrderCaveat.None,
            "Back in stock around 25 October" },
        { new(TemporarilyUnavailable), false, NotOrderableReason.TemporarilyUnavailable, OrderCaveat.None, "Temporarily out of stock" },
        { new(TemporarilyUnavailable, Ranges: RangeStanding.InActiveRange), false, NotOrderableReason.TemporarilyUnavailable,
            OrderCaveat.None, "Temporarily out of stock" },
        { new(Discontinuing), true, null, OrderCaveat.Discontinuing, "Being discontinued" },
        { new(RunOut, RunOutRemaining: 120m), true, null, OrderCaveat.LimitedStock, "Limited stock, no restock - about 120 left" },
        { new(RunOut, RunOutRemaining: 0m), false, NotOrderableReason.RunOutExhausted, OrderCaveat.None, "Unavailable - retired" },
        { new(RunOut, RunOutRemaining: -20m), false, NotOrderableReason.RunOutExhausted, OrderCaveat.None, "Unavailable - retired" },
        { new(Unavailable), false, NotOrderableReason.Retired, OrderCaveat.None, "Unavailable - retired" },
        { new(Active, Ranges: RangeStanding.EveryRangeArchived), false, NotOrderableReason.NoActiveRange, OrderCaveat.None,
            "Unavailable - no longer in an active range" },
        // Gone for good outranks coming back.
        { new(TemporarilyUnavailable, new DateOnly(2026, 10, 25), RangeStanding.EveryRangeArchived), false,
            NotOrderableReason.NoActiveRange, OrderCaveat.None, "Unavailable - no longer in an active range" },
        { new(Unavailable, Ranges: RangeStanding.EveryRangeArchived), false, NotOrderableReason.Retired, OrderCaveat.None,
            "Unavailable - retired" }
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Should_AnswerOrderableAndWhyNot_When_AsAvailabilityRuleSays(ProductAvailabilityFacts facts, bool orderable,
        NotOrderableReason? reason, OrderCaveat caveat, string label)
    {
        Orderability answer = ProductOrderability.Of(facts);

        Assert.Equal((orderable, reason, caveat), (answer.IsOrderable, answer.Reason, answer.Caveat));
        Assert.Equal(label, ProductAvailabilityText.Label(answer, Today));
    }

    [Theory]
    [InlineData(RangeStanding.InActiveRange, true, null)]
    [InlineData(RangeStanding.EveryRangeArchived, false, NotOrderableReason.NoActiveRange)]
    public void Should_ApplyDirectRetirementBeforeRangeStanding_AndRestoreTheRangeRuleOnReinstatement(
        RangeStanding ranges, bool activeIsOrderable, NotOrderableReason? activeReason)
    {
        Orderability retired = ProductOrderability.Of(new(Unavailable, Ranges: ranges));
        Orderability reinstated = ProductOrderability.Of(new(Active, Ranges: ranges));

        Assert.False(retired.IsOrderable);
        Assert.Equal(NotOrderableReason.Retired, retired.Reason);
        Assert.Equal(activeIsOrderable, reinstated.IsOrderable);
        Assert.Equal(activeReason, reinstated.Reason);
    }

    [Fact]
    public void Should_KeepTemporaryReason_When_ExpectedBackHasPassedInAnActiveRange()
    {
        Orderability answer = ProductOrderability.Of(new(TemporarilyUnavailable, Today.AddDays(-1), RangeStanding.InActiveRange));

        Assert.False(answer.IsOrderable);
        Assert.Equal(NotOrderableReason.TemporarilyUnavailable, answer.Reason);
        Assert.Equal("Back in stock around 30 September", ProductAvailabilityText.Label(answer, Today));
    }

    [Fact] // D2
    public void Should_AddTheYear_When_ExpectedBackIsInALaterYear() =>
        Assert.Equal("Back in stock around 25 January 2027",
            ProductAvailabilityText.Label(ProductOrderability.Of(new(TemporarilyUnavailable, new DateOnly(2027, 1, 25))), Today));

    [Fact] // MI-14: a passed date changes nothing
    public void Should_KeepThePassedDate_When_ExpectedBackHasPassed() =>
        Assert.Equal("Back in stock around 25 September",
            ProductAvailabilityText.Label(ProductOrderability.Of(new(TemporarilyUnavailable, new DateOnly(2026, 9, 25))), Today));
}
