using System.Security.Claims;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Users;
using FieldSales.Identity.Services.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Users;

[Trait("Category", "Unit")]
public sealed class UserMutationTests
{
    private static readonly UserId Target = UserId.Create("user-1");
    private static readonly UserId Actor = UserId.Create("admin");
    private readonly Mock<IIdentityUserAdministrationStore> store = new(MockBehavior.Strict);
    private readonly List<AdminAuditEvent> events = [];
    private readonly UserDetailsService service;

    public UserMutationTests()
    {
        var writer = new Mock<IAuditWriter>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((entry, _) => events.Add(entry)).Returns(Task.CompletedTask);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Actor.Value)], "Test"))
        };
        var policy = new ReservedClaimTypePolicy(Options.Create(new IdentityOptions()));
        service = new UserDetailsService(store.Object, null!, policy, null!, writer.Object,
            Mock.Of<IHttpContextAccessor>(accessor => accessor.HttpContext == http));
    }

    [Theory]
    [InlineData("  ", "value", "Claim type is required.", "ValidationFailed")]
    [InlineData("department", " ", "Claim value is required.", "ValidationFailed")]
    [InlineData(" role ", " ", "Claim value is required.", "ValidationFailed")]
    [InlineData(" role ", "admin", "is a reserved claim type", "ReservedClaimType")]
    public async Task AddClaim_RejectsInvalidInputBeforeWriting(string type, string value, string error, string reason)
    {
        var result = await service.AddClaimAsync(Target, new(type, value));

        Assert.Equal(AdminMutationStatus.Denied, result.Status);
        Assert.Contains(error, result.ErrorMessage);
        AssertDenied(AuditAction.AddClaim, new AuditReasonCode(reason));
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddClaim_ReportsTheFieldOverItsLimit(bool overlongType)
    {
        string type = new('x', ValidationConstants.MaxClaimTypeLength + (overlongType ? 1 : 0));
        string value = new('y', ValidationConstants.MaxClaimValueLength + (overlongType ? 0 : 1));

        var result = await service.AddClaimAsync(Target, new(type, value));

        Assert.StartsWith(overlongType ? "Claim type cannot exceed" : "Claim value cannot exceed", result.ErrorMessage);
        AssertDenied(AuditAction.AddClaim, AuditReasonCode.ValidationFailed);
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ClaimMutationStatus.UserNotFound, AdminMutationStatus.NotFound, "User not found.")]
    [InlineData(ClaimMutationStatus.ValidationFailed, AdminMutationStatus.Denied, "Rejected by store")]
    [InlineData(ClaimMutationStatus.AlreadyExists, AdminMutationStatus.Denied, "This exact claim is already assigned to the user.")]
    public async Task AddClaim_TrimsOnlyTypeAndReportsStoreFailure(ClaimMutationStatus failure, AdminMutationStatus status, string message)
    {
        store.Setup(s => s.AddClaimAsync(Target, new UserClaim("department", " Sales "), default))
            .ReturnsAsync(new ClaimMutationOutcome(failure, "Pat", "Rejected by store"));

        var result = await service.AddClaimAsync(Target, new(" department ", " Sales "));

        Assert.Equal((status, message), (result.Status, result.ErrorMessage));
        AssertDenied(AuditAction.AddClaim, status == AdminMutationStatus.NotFound ? AuditReasonCode.NotFound : AuditReasonCode.ValidationFailed);
    }

    [Fact]
    public async Task RemoveClaim_RequiresAType()
    {
        var result = await service.RemoveClaimAsync(Target, default);

        Assert.Equal("Claim type is required.", result.ErrorMessage);
        AssertDenied(AuditAction.RemoveClaim, AuditReasonCode.ValidationFailed);
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ClaimMutationStatus.Applied, AdminMutationStatus.Succeeded, null)]
    [InlineData(ClaimMutationStatus.UserNotFound, AdminMutationStatus.NotFound, "User not found.")]
    [InlineData(ClaimMutationStatus.ValidationFailed, AdminMutationStatus.Denied, "Rejected by store")]
    public async Task RemoveClaim_AllowsLegacyReservedClaims(ClaimMutationStatus outcome, AdminMutationStatus status, string? message)
    {
        store.Setup(s => s.RemoveClaimAsync(Target, new UserClaim("role", "admin"), default))
            .ReturnsAsync(new ClaimMutationOutcome(outcome, "Pat", "Rejected by store"));

        var result = await service.RemoveClaimAsync(Target, new(" role ", "admin"));

        Assert.Equal((status, message), (result.Status, result.ErrorMessage));
        var entry = Assert.Single(events);
        Assert.Equal(AuditAction.RemoveClaim, entry.Action);
        Assert.Equal(result.Success ? AuditOutcome.Succeeded : AuditOutcome.Denied, entry.Outcome);
    }

    [Theory]
    [InlineData(RoleAdditionStatus.UserNotFound, AdminMutationStatus.NotFound, "User not found.")]
    [InlineData(RoleAdditionStatus.RoleNotFound, AdminMutationStatus.NotFound, "Role not found.")]
    [InlineData(RoleAdditionStatus.ValidationFailed, AdminMutationStatus.Denied, "Rejected by store")]
    public async Task AddRole_ReportsStoreDenial(RoleAdditionStatus outcome, AdminMutationStatus status, string message)
    {
        store.Setup(s => s.AddRoleAsync(Target, "Sales", default))
            .ReturnsAsync(new RoleAdditionOutcome(outcome, "Pat", "Rejected by store"));

        var result = await service.AddRoleAsync(Target, "Sales");

        Assert.Equal((status, message), (result.Status, result.ErrorMessage));
        AssertDenied(AuditAction.AddRole, status == AdminMutationStatus.NotFound ? AuditReasonCode.NotFound : AuditReasonCode.ValidationFailed);
    }

    [Fact]
    public async Task AddRole_AlreadyMember_DoesNotAuditANewGrant()
    {
        store.Setup(s => s.AddRoleAsync(Target, "Sales", default))
            .ReturnsAsync(new RoleAdditionOutcome(RoleAdditionStatus.AlreadyMember, "Pat", null));

        Assert.True((await service.AddRoleAsync(Target, "Sales")).Success);
        Assert.Empty(events);
    }

    [Theory]
    [InlineData(RoleRemovalStatus.UserNotFound, AdminMutationStatus.NotFound, "NotFound", "User not found.")]
    [InlineData(RoleRemovalStatus.RoleNotFound, AdminMutationStatus.NotFound, "NotFound", "Role not found.")]
    [InlineData(RoleRemovalStatus.SelfDemotionBlocked, AdminMutationStatus.Denied, "SelfDemotion", "your own SysAdmin role")]
    [InlineData(RoleRemovalStatus.LastProtectedMemberBlocked, AdminMutationStatus.Denied, "LastAdministrator", "'Pat' is the last SysAdmin")]
    [InlineData(RoleRemovalStatus.ValidationFailed, AdminMutationStatus.ValidationFailed, "ValidationFailed", "Rejected by store")]
    public async Task RemoveRole_PreservesTheDenialReason(RoleRemovalStatus outcome, AdminMutationStatus status, string reason, string error)
    {
        store.Setup(s => s.RemoveRoleAsync(Target, "SysAdmin", "SysAdmin", Actor, default))
            .ReturnsAsync(new RoleRemovalOutcome(outcome, "Pat", false, "Rejected by store"));

        var result = await service.RemoveRoleAsync(Target, "SysAdmin");

        Assert.Equal((status, reason), (result.Status, result.ReasonCode));
        Assert.Contains(error, result.ErrorMessage);
        AssertDenied(AuditAction.RemoveRole, new AuditReasonCode(reason));
    }

    private void AssertDenied(AuditAction action, AuditReasonCode reason)
    {
        var entry = Assert.Single(events);
        Assert.Equal((action, AuditOutcome.Denied, reason, Target.Value), (entry.Action, entry.Outcome, entry.ReasonCode, entry.TargetId));
    }
}
