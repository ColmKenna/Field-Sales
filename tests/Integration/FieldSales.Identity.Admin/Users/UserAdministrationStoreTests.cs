using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Users;

[Trait("Category", "Integration")]
public sealed class UserAdministrationStoreTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public async Task FindUserDetailsAsync_DefaultId_ReturnsNull()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        Assert.Null(await store.FindUserDetailsAsync(default));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    public async Task FindUserDetailsAsync_UnnamedUser_UsesIdAndChecksLockoutExpiry(int? days, bool locked)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var user = new ApplicationUser { LockoutEnd = days.HasValue ? now.AddDays(days.Value) : null };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var details = await store.FindUserDetailsAsync(UserId.Create(user.Id));

        Assert.NotNull(details);
        Assert.Equal(user.Id, details.UserName);
        Assert.Equal(locked, details.IsLockedOut);
        Assert.Equal(user.LockoutEnd, details.LockoutEnd);
    }

    [Fact]
    public async Task FindUserDetailsAsync_AssignedRolesAndClaims_ReturnsSortedMembershipAndAvailableRoles()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = NewUser();
        var first = NewRole("Alpha");
        var last = NewRole("Zulu");
        var other = NewRole("Other");
        db.Users.Add(user);
        db.Roles.AddRange(last, first, other);
        db.UserRoles.AddRange(
            new IdentityUserRole<string> { UserId = user.Id, RoleId = last.Id },
            new IdentityUserRole<string> { UserId = user.Id, RoleId = first.Id });
        db.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id, ClaimType = "dept", ClaimValue = "Sales" });
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var details = await store.FindUserDetailsAsync(UserId.Create(user.Id));

        Assert.NotNull(details);
        Assert.Equal(user.UserName, details.UserName);
        Assert.Equal(new[] { first.Name!, last.Name! }, details.AssignedRoles);
        Assert.Contains(other.Name!, details.AllRoles);
        Assert.Equal(new UserClaim("dept", "Sales"), Assert.Single(details.Claims));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("missing-user", "missing-user")]
    public async Task AddRoleAsync_MissingUser_ReturnsRequestedId(string? requested, string expected)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        UserId id = requested is null ? default : UserId.Create(requested);

        var result = await store.AddRoleAsync(id, "SysAdmin");

        Assert.Equal(new RoleAdditionOutcome(RoleAdditionStatus.UserNotFound, expected, null), result);
    }

    [Fact]
    public async Task AddRoleAsync_MissingRole_UsesUnnamedUsersId()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = new ApplicationUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var result = await store.AddRoleAsync(UserId.Create(user.Id), Guid.NewGuid().ToString());

        Assert.Equal(new RoleAdditionOutcome(RoleAdditionStatus.RoleNotFound, user.Id, null), result);
        Assert.False(await db.UserRoles.AnyAsync(row => row.UserId == user.Id));
    }

    [Fact]
    public async Task AddRoleAsync_RepeatedGrant_CreatesOnlyOneMembership()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = NewUser();
        var role = NewRole("Operator");
        db.Users.Add(user);
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        var id = UserId.Create(user.Id);

        var first = await store.AddRoleAsync(id, role.Name!);
        var second = await store.AddRoleAsync(id, role.Name!);

        Assert.Equal(new RoleAdditionOutcome(RoleAdditionStatus.Added, user.UserName!, null), first);
        Assert.Equal(first with { Status = RoleAdditionStatus.AlreadyMember }, second);
        Assert.Equal(role.Id, await db.UserRoles.Where(row => row.UserId == user.Id)
            .Select(row => row.RoleId).SingleAsync());
    }

    [Fact]
    public async Task AddRoleAsync_IdentityRejectsUnnamedUser_DoesNotPersistMembership()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = new ApplicationUser();
        var role = NewRole("Operator");
        db.Users.Add(user);
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var result = await store.AddRoleAsync(UserId.Create(user.Id), role.Name!);

        Assert.Equal(RoleAdditionStatus.ValidationFailed, result.Status);
        Assert.Equal(user.Id, result.TargetName);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.False(await db.UserRoles.AnyAsync(row => row.UserId == user.Id));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("missing-user", "missing-user")]
    public async Task RotateSecurityStampAsync_MissingUser_ReturnsRequestedId(string? requested, string expected)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        UserId id = requested is null ? default : UserId.Create(requested);

        var result = await store.RotateSecurityStampAsync(new UserActionContext(id, null));

        Assert.Equal(new SecurityStampRotationOutcome(SecurityStampRotationStatus.UserNotFound, expected), result);
    }

    [Fact]
    public async Task RotateSecurityStampAsync_SelfAction_PreservesStampAndUsesFallbackName()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = new ApplicationUser { SecurityStamp = Guid.NewGuid().ToString() };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var id = UserId.Create(user.Id);
        var original = user.SecurityStamp;
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var result = await store.RotateSecurityStampAsync(new UserActionContext(id, id));

        Assert.Equal(new SecurityStampRotationOutcome(SecurityStampRotationStatus.SelfActionBlocked, user.Id), result);
        Assert.Equal(original, await ReadStampAsync(db, user.Id));
    }

    [Fact]
    public async Task RotateSecurityStampAsync_IdentityRejectsUnnamedUser_ThrowsAndPreservesStamp()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = new ApplicationUser { SecurityStamp = Guid.NewGuid().ToString() };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var original = user.SecurityStamp;
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.RotateSecurityStampAsync(new UserActionContext(UserId.Create(user.Id), null)));

        Assert.Equal("The user's security stamp could not be updated.", error.Message);
        Assert.Equal(original, await ReadStampAsync(db, user.Id));
    }

    [Fact]
    public async Task RotateSecurityStampAsync_DifferentActor_PersistsNewStamp()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var original = user.SecurityStamp;
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        var context = new UserActionContext(UserId.Create(user.Id), UserId.Create("other-admin"));

        var result = await store.RotateSecurityStampAsync(context);

        Assert.Equal(new SecurityStampRotationOutcome(SecurityStampRotationStatus.Succeeded, user.UserName!), result);
        var persisted = await ReadStampAsync(db, user.Id);
        Assert.False(string.IsNullOrWhiteSpace(persisted));
        Assert.NotEqual(original, persisted);
    }

    private static Task<string?> ReadStampAsync(ApplicationDbContext db, string id) =>
        db.Users.Where(user => user.Id == id).Select(user => user.SecurityStamp).SingleAsync();

    private static ApplicationUser NewUser()
    {
        var name = $"user-{Guid.NewGuid():N}";
        return new ApplicationUser
        {
            UserName = name,
            Email = $"{name}@sales.local",
            SecurityStamp = Guid.NewGuid().ToString()
        };
    }

    private static IdentityRole NewRole(string prefix)
    {
        var name = $"{prefix}-{Guid.NewGuid():N}";
        return new IdentityRole(name) { NormalizedName = name.ToUpperInvariant() };
    }
}
