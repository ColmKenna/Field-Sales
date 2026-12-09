using FieldSales.Api.Coverage;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class CoverageRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  Covering leave  ")]
    public void Should_AcceptTheReason_When_ARequestSendsNoneOrTrimmedText(string? reason) =>
        CoverageRules.ValidateReason(reason);

    [Theory]
    [InlineData("Covering leave\n")]
    [InlineData("Covering\tleave")]
    public void Should_RefuseTheReason_When_ARequestSendsAControlCharacterEvenAtTheEnd(string reason) =>
        AssertReasonRefused(() => CoverageRules.ValidateReason(reason));

    [Fact]
    public void Should_MeasureTheTrimmedReason_When_ARequestSendsLongText()
    {
        CoverageRules.ValidateReason("  " + new string('a', 1000) + "  ");
        AssertReasonRefused(() => CoverageRules.ValidateReason(new string('a', 1001)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  Covering leave  ", "Covering leave")]
    // A record trims first, so a trailing line break is removed rather than refused.
    [InlineData("Covering leave\n", "Covering leave")]
    public void Should_StoreTheTrimmedReasonOrNone_When_ARecordCapturesIt(string? reason, string? stored) =>
        Assert.Equal(stored, CoverageRules.NormalizeReason(reason));

    [Fact]
    public void Should_RefuseTheStoredReason_When_ItHasAnInnerControlCharacterOrIsTooLong()
    {
        AssertReasonRefused(() => CoverageRules.NormalizeReason("Covering\tleave"));
        AssertReasonRefused(() => CoverageRules.NormalizeReason(new string('a', 1001)));
    }

    [Fact]
    public void Should_ReturnTheBytes_When_TheVersionIsEightBytesOfBase64() =>
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], CoverageRules.ParseVersion(Convert.ToBase64String([1, 2, 3, 4, 5, 6, 7, 8])));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AQID")]
    public void Should_AskForAReload_When_TheVersionIsMissingMalformedOrTheWrongLength(string? version)
    {
        var error = Assert.Throws<CoverageValidationException>(() => CoverageRules.ParseVersion(version));
        Assert.Equal(("Version", "Reload this page before saving."), (error.Field, error.Message));
    }

    private static void AssertReasonRefused(Action validate)
    {
        var error = Assert.Throws<CoverageValidationException>(validate);
        Assert.Equal(("Reason", "Enter a reason of up to 1000 characters."), (error.Field, error.Message));
    }
}
