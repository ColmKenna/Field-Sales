using System.Security.Claims;
using FieldSales.Api.Coverage;
using FieldSales.StaffAccess;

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

    [Fact]
    public void Should_PreferHeadOfficeRole_When_ActorHasBothRoles()
    {
        ClaimsPrincipal both = Principal("niamh", BusinessRoles.SalesManager, BusinessRoles.HeadOfficeUser);
        ClaimsPrincipal managerOnly = Principal("orla", BusinessRoles.SalesManager);

        Assert.Equal(BusinessRoles.HeadOfficeUser, CoverageRules.ActingRole(both));
        Assert.Equal(BusinessRoles.SalesManager, CoverageRules.ActingRole(managerOnly));
    }

    [Fact]
    public void Should_CheckHeadOfficeRoleAndSubject_When_CallingIsHeadOffice()
    {
        Assert.True(CoverageRules.IsHeadOffice(Principal("niamh", BusinessRoles.HeadOfficeUser)));
        Assert.False(CoverageRules.IsHeadOffice(Principal("orla", BusinessRoles.SalesManager)));
        Assert.False(CoverageRules.IsHeadOffice(Principal(null, BusinessRoles.HeadOfficeUser)));
    }

    [Fact]
    public void Should_AllowManagerOrHeadOfficeAndForbidOthers_When_CallingRequireManagerOrHeadOffice()
    {
        CoverageRules.RequireManagerOrHeadOffice(Principal("orla", BusinessRoles.SalesManager));
        CoverageRules.RequireManagerOrHeadOffice(Principal("niamh", BusinessRoles.HeadOfficeUser));

        Assert.Throws<CoverageReadForbiddenException>(() =>
            CoverageRules.RequireManagerOrHeadOffice(Principal(null, BusinessRoles.HeadOfficeUser)));
        Assert.Throws<CoverageReadForbiddenException>(() =>
            CoverageRules.RequireManagerOrHeadOffice(Principal("colm", BusinessRoles.FieldSalesperson)));
    }

    [Fact]
    public void Should_ReturnSubjectAndBusinessRoles_When_ReadingActor()
    {
        ClaimsPrincipal actor = Principal("niamh", BusinessRoles.HeadOfficeUser, BusinessRoles.SalesManager, "SysAdmin");

        var (subject, roles) = CoverageRules.Actor(actor);

        Assert.Equal("niamh", subject);
        Assert.Equal([BusinessRoles.SalesManager, BusinessRoles.HeadOfficeUser], roles);
        Assert.Throws<CoverageReadForbiddenException>(() =>
            CoverageRules.Actor(Principal(null, BusinessRoles.HeadOfficeUser)));
    }

    [Theory]
    [InlineData(true, new[] { BusinessRoles.FieldSalesperson }, true)]
    [InlineData(false, new[] { BusinessRoles.FieldSalesperson }, false)]
    [InlineData(true, new[] { BusinessRoles.SalesManager }, false)]
    [InlineData(true, new string[0], false)]
    public void Should_RequireAvailableFieldSalesperson_When_CheckingIsActiveRep(bool available, string[] roles, bool expected)
    {
        StaffDirectoryEntry entry = new("colm", "Colm", roles, available);

        Assert.Equal(expected, CoverageRules.IsActiveRep(entry));
    }

    private static ClaimsPrincipal Principal(string? subject, params string[] roles)
    {
        List<Claim> claims = [];
        if (subject is not null)
            claims.Add(new Claim("sub", subject));
        claims.AddRange(roles.Select(role => new Claim("role", role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer", "name", "role"));
    }
}
