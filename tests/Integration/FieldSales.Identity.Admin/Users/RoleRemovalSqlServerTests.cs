using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Users;

[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Identity")]
public sealed class RoleRemovalSqlServerTests(Task02SqlServerFactory factory)
{
    [Fact]
    public async Task RemoveRoleAsync_MissingUser_ReturnsRequestedIdBeforeLookingUpRole()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        var id = UserId.Create(Guid.NewGuid().ToString());

        var result = await store.RemoveRoleAsync(id, "Missing", "SysAdmin", null);

        Assert.Equal(new RoleRemovalOutcome(RoleRemovalStatus.UserNotFound, id.Value, false, null), result);
    }

    [Fact]
    public async Task RemoveRoleAsync_MissingRoleAndUnnamedUser_UsesUserIdAsTarget()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = new ApplicationUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var result = await store.RemoveRoleAsync(UserId.Create(user.Id), Guid.NewGuid().ToString(), "SysAdmin", null);

        Assert.Equal(new RoleRemovalOutcome(RoleRemovalStatus.RoleNotFound, user.Id, false, null), result);
    }

    [Fact]
    public async Task RemoveRoleAsync_RepeatedRemoval_ReportsOnlyTheFirstChange()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var (user, role) = await SeedMemberAsync(db);
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        var id = UserId.Create(user.Id);

        var first = await store.RemoveRoleAsync(id, role.Name!, "SysAdmin", null);
        var second = await store.RemoveRoleAsync(id, role.Name!, "SysAdmin", null);

        Assert.Equal(new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, user.UserName!, true, null), first);
        Assert.Equal(first with { RoleWasRemoved = false }, second);
        Assert.False(await db.UserRoles.AnyAsync(row => row.UserId == user.Id && row.RoleId == role.Id));
    }

    [Theory]
    [InlineData(true, RoleRemovalStatus.SelfDemotionBlocked)]
    [InlineData(false, RoleRemovalStatus.LastProtectedMemberBlocked)]
    public async Task RemoveRoleAsync_ProtectedSoleMember_PreservesMembershipAndDenialReason(
        bool actingOnSelf, RoleRemovalStatus expected)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var (user, role) = await SeedMemberAsync(db);
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        var id = UserId.Create(user.Id);
        var actor = actingOnSelf ? id : UserId.Create(Guid.NewGuid().ToString());

        var result = await store.RemoveRoleAsync(id, role.Name!, role.NormalizedName!, actor);

        Assert.Equal(new RoleRemovalOutcome(expected, user.UserName!, false, null), result);
        Assert.True(await db.UserRoles.AnyAsync(row => row.UserId == user.Id && row.RoleId == role.Id));
    }

    [Fact]
    public async Task RemoveRoleAsync_AnotherProtectedMemberRemains_RemovesOnlyTheTarget()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var (user, role) = await SeedMemberAsync(db);
        var actor = new ApplicationUser { UserName = $"actor-{Guid.NewGuid():N}" };
        db.Users.Add(actor);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = actor.Id, RoleId = role.Id });
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();

        var result = await store.RemoveRoleAsync(UserId.Create(user.Id), role.Name!, role.Name!, UserId.Create(actor.Id));

        Assert.Equal(new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, user.UserName!, true, null), result);
        Assert.Equal(actor.Id, await db.UserRoles.Where(row => row.RoleId == role.Id)
            .Select(row => row.UserId).SingleAsync());
    }

    [Fact]
    public async Task RemoveRoleAsync_ConcurrencyFailure_RollsBackMembershipAndStampChange()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var (user, role) = await SeedMemberAsync(db);
        var store = scope.ServiceProvider.GetRequiredService<IIdentityUserAdministrationStore>();
        var originalStamp = user.ConcurrencyStamp;
        var conflictingStamp = Guid.NewGuid().ToString();
        db.SavingChanges += (_, _) =>
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            Assert.Equal(1, db.Users.Where(stored => stored.Id == user.Id)
                .ExecuteUpdate(update => update.SetProperty(stored => stored.ConcurrencyStamp, conflictingStamp)));
        };

        var result = await store.RemoveRoleAsync(UserId.Create(user.Id), role.Name!, "SysAdmin", null);

        Assert.Equal(RoleRemovalStatus.ValidationFailed, result.Status);
        Assert.False(result.RoleWasRemoved);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        await using var verification = factory.Services.CreateAsyncScope();
        var persisted = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await persisted.UserRoles.AnyAsync(row => row.UserId == user.Id && row.RoleId == role.Id));
        Assert.Equal(originalStamp, await persisted.Users.Where(stored => stored.Id == user.Id)
            .Select(stored => stored.ConcurrencyStamp).SingleAsync());
    }

    private static async Task<(ApplicationUser User, IdentityRole Role)> SeedMemberAsync(ApplicationDbContext db)
    {
        var name = $"user-{Guid.NewGuid():N}";
        var user = new ApplicationUser { UserName = name, Email = $"{name}@sales.local" };
        var roleName = $"Operator-{Guid.NewGuid():N}";
        var role = new IdentityRole(roleName) { NormalizedName = roleName.ToUpperInvariant() };
        db.Users.Add(user);
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
        await db.SaveChangesAsync();
        return (user, role);
    }
}
