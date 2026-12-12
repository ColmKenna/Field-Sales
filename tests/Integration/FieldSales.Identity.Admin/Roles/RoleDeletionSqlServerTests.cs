using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Services.Roles;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Roles;

[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Identity")]
public sealed class RoleDeletionSqlServerTests(Task02SqlServerFactory factory)
{
    [Fact]
    public async Task DeleteRoleAsync_PersistedRoleWithNullName_ReturnsIdAsTargetName()
    {
        var role = new IdentityRole { Name = null };
        await using (var setup = factory.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Roles.Add(role);
            await db.SaveChangesAsync();
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();
        var result = await store.DeleteRoleAsync(RoleId.Create(role.Id), "SysAdmin");

        Assert.Equal((RoleDeleteOutcome.Succeeded, role.Id), result);
        await using var verification = factory.Services.CreateAsyncScope();
        var persisted = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await persisted.Roles.AnyAsync(stored => stored.Id == role.Id));
    }

    [Fact]
    public async Task DeleteRoleAsync_MissingRole_ReturnsRoleNotFoundWithRequestedId()
    {
        var missingId = RoleId.Create(Guid.NewGuid().ToString());
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        var result = await store.DeleteRoleAsync(missingId, "SysAdmin");

        Assert.Equal((RoleDeleteOutcome.RoleNotFound, missingId.Value), result);
    }

    [Fact]
    public async Task DeleteRoleAsync_IdentityRejectsStaleRole_RollsBackTransaction()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var role = new IdentityRole($"Operator-{Guid.NewGuid():N}");
        Assert.True((await manager.CreateAsync(role)).Succeeded);
        var originalStamp = role.ConcurrencyStamp;
        var conflictingStamp = Guid.NewGuid().ToString();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        // Change the persisted stamp inside the deletion transaction before EF saves.
        // Identity's DELETE then matches no rows, and rollback must undo this write.
        db.SavingChanges += (_, _) =>
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            Assert.Equal(1, db.Roles.Where(stored => stored.Id == role.Id)
                .ExecuteUpdate(update => update.SetProperty(stored => stored.ConcurrencyStamp, conflictingStamp)));
        };

        var result = await store.DeleteRoleAsync(RoleId.Create(role.Id), "SysAdmin");

        Assert.Equal((RoleDeleteOutcome.ValidationFailed, role.Name), result);
        await using var verification = factory.Services.CreateAsyncScope();
        var persisted = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(originalStamp, await persisted.Roles.Where(stored => stored.Id == role.Id)
            .Select(stored => stored.ConcurrencyStamp).SingleAsync());
    }

    [Fact]
    public async Task DeleteRoleAsync_ProtectedNameWithDifferentCase_PreservesRole()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = await db.Roles.Where(role => role.Name == "SysAdmin").Select(role => role.Id).SingleAsync();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        var result = await store.DeleteRoleAsync(RoleId.Create(roleId), "sysadmin");

        Assert.Equal((RoleDeleteOutcome.ProtectedRoleBlocked, "SysAdmin"), result);
        await using var verification = factory.Services.CreateAsyncScope();
        var persisted = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await persisted.Roles.AnyAsync(role => role.Id == roleId));
    }

    [Fact]
    public async Task DeleteRoleAsync_OrdinaryRole_CommitsDeletion()
    {
        var role = new IdentityRole($"Operator-{Guid.NewGuid():N}");
        await using (var setup = factory.Services.CreateAsyncScope())
        {
            var manager = setup.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await manager.CreateAsync(role)).Succeeded);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();
        var result = await store.DeleteRoleAsync(RoleId.Create(role.Id), "SysAdmin");

        Assert.Equal((RoleDeleteOutcome.Succeeded, role.Name), result);
        await using var verification = factory.Services.CreateAsyncScope();
        var persisted = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await persisted.Roles.AnyAsync(stored => stored.Id == role.Id));
    }
}
