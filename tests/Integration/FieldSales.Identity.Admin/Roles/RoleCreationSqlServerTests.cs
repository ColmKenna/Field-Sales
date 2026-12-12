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
public sealed class RoleCreationSqlServerTests(Task02SqlServerFactory factory)
{
    [Fact]
    public async Task CreateRoleAsync_NewName_CommitsRoleWithReturnedId()
    {
        var name = $"Operator-{Guid.NewGuid():N}";
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        var result = await store.CreateRoleAsync(new RoleCreateInputModel { Name = name });

        Assert.Equal(RoleCreateOutcome.Succeeded, result.Status);
        Assert.Null(result.ErrorMessage);
        await using var verification = factory.Services.CreateAsyncScope();
        var db = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await db.Roles.SingleAsync(role => role.Name == name);
        Assert.Equal(RoleId.Create(persisted.Id), result.RoleId);
        Assert.Equal(name.ToUpperInvariant(), persisted.NormalizedName);
    }

    [Fact]
    public async Task CreateRoleAsync_DuplicateNameWithDifferentCase_PreservesExistingRole()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var originalId = await db.Roles.Where(role => role.NormalizedName == "SYSADMIN")
            .Select(role => role.Id).SingleAsync();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        var result = await store.CreateRoleAsync(new RoleCreateInputModel { Name = "sysadmin" });

        Assert.Equal(RoleCreateOutcome.NameCollision, result.Status);
        Assert.Null(result.RoleId);
        Assert.Null(result.ErrorMessage);
        await using var verification = factory.Services.CreateAsyncScope();
        var persisted = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existing = await persisted.Roles.SingleAsync(role => role.NormalizedName == "SYSADMIN");
        Assert.Equal(originalId, existing.Id);
        Assert.Equal("SysAdmin", existing.Name);
    }

    [Fact]
    public async Task CreateRoleAsync_IdentityRejectsRole_RollsBackDatabaseWrite()
    {
        var name = $"Rejected-{Guid.NewGuid():N}";
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var manager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        manager.RoleValidators.Add(new RejectAfterWriteValidator(db));
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        var result = await store.CreateRoleAsync(new RoleCreateInputModel { Name = name });

        Assert.Equal(RoleCreateOutcome.ValidationFailed, result.Status);
        Assert.Null(result.RoleId);
        Assert.Contains(RejectAfterWriteValidator.Description, result.ErrorMessage);
        await using var verification = factory.Services.CreateAsyncScope();
        var persisted = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await persisted.Roles.AnyAsync(role => role.Name == name));
    }

    private sealed class RejectAfterWriteValidator(ApplicationDbContext db) : IRoleValidator<IdentityRole>
    {
        public const string Description = "Role rejected by the test validator.";

        public async Task<IdentityResult> ValidateAsync(RoleManager<IdentityRole> manager, IdentityRole role)
        {
            // Make rollback observable by flushing a row inside the store's transaction.
            Assert.NotNull(db.Database.CurrentTransaction);
            db.Roles.Add(role);
            Assert.Equal(1, await db.SaveChangesAsync());
            return IdentityResult.Failed(new IdentityError { Code = "TestRejection", Description = Description });
        }
    }
}
