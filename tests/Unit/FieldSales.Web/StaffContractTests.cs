using System.Security.Claims;
using FieldSales.StaffAccess;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class StaffContractTests
{
    [Theory]
    [InlineData("fieldsales.api", true)]
    [InlineData("openid fieldsales.api profile", true)]
    [InlineData("fieldsales.api.extra", false)]
    [InlineData("prefix-fieldsales.api", false)]
    [InlineData("FIELDSALES.API", false)]
    public void ScopeMatching_UsesExactSpaceSeparatedValues(string scope, bool expected)
    {
        ClaimsPrincipal principal = new(new ClaimsIdentity([new Claim("scope", "openid"), new Claim("scope", scope)]));
        Assert.Equal(expected, principal.HasScope(StaffApiContract.Scope));
    }

    [Fact]
    public void SubjectLookup_PreservesFirstSubClaimPrecedence()
    {
        ClaimsPrincipal principal = new(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "legacy"), new Claim("sub", "first"), new Claim("sub", "second")]));
        Assert.Equal("first", principal.GetStaffSubject());
    }

    [Fact]
    public void RoleReplacement_ReturnsRemovedRolesAndPreservesUnrelatedClaims()
    {
        ClaimsPrincipal principal = new(new ClaimsIdentity([
            new Claim("role", BusinessRoles.HeadOfficeUser), new Claim("role", "SysAdmin"), new Claim("sub", "staff")]));
        StaffRoleReplacement change = StaffRoleClaims.ReplaceBusinessRoles(principal, [BusinessRoles.SalesManager]);
        Assert.True(change.Changed);
        Assert.Equal([BusinessRoles.HeadOfficeUser], change.RemovedRoles);
        Assert.True(principal.HasClaim("role", "SysAdmin"));
        Assert.True(principal.HasClaim("role", BusinessRoles.SalesManager));
        Assert.False(principal.HasClaim("role", BusinessRoles.HeadOfficeUser));
        Assert.False(StaffRoleClaims.ReplaceBusinessRoles(principal, [BusinessRoles.SalesManager]).Changed);
    }

    [Fact]
    public void Should_ThrowInvalidDataException_When_ReplacingWithUnknownRole()
    {
        ClaimsPrincipal principal = new(new ClaimsIdentity([new Claim("sub", "staff")]));

        Assert.Throws<InvalidDataException>(() => StaffRoleClaims.ReplaceBusinessRoles(principal, ["NotARole"]));
    }

    [Fact]
    public void Should_RemoveBusinessRolesAcrossMultipleIdentities_When_ReplacingRoles()
    {
        ClaimsIdentity first = new([new Claim("role", BusinessRoles.HeadOfficeUser), new Claim("role", "SysAdmin")]);
        ClaimsIdentity second = new([new Claim("role", BusinessRoles.SalesManager)]);
        ClaimsPrincipal principal = new([first, second]);

        StaffRoleReplacement change = StaffRoleClaims.ReplaceBusinessRoles(principal, [BusinessRoles.FieldSalesperson]);

        Assert.True(change.Changed);
        Assert.Equal([BusinessRoles.HeadOfficeUser, BusinessRoles.SalesManager], change.RemovedRoles);
        Assert.True(principal.HasClaim("role", BusinessRoles.FieldSalesperson));
        Assert.True(principal.HasClaim("role", "SysAdmin"));
        Assert.False(principal.HasClaim("role", BusinessRoles.HeadOfficeUser));
        Assert.False(principal.HasClaim("role", BusinessRoles.SalesManager));
    }

    [Fact]
    public void Should_ReturnNullSubject_When_PrincipalOrSubClaimIsMissing()
    {
        ClaimsPrincipal? missingPrincipal = null;
        ClaimsPrincipal withoutSub = new(new ClaimsIdentity([new Claim("name", "colm")]));

        Assert.Null(missingPrincipal.GetStaffSubject());
        Assert.Null(withoutSub.GetStaffSubject());
    }
}
