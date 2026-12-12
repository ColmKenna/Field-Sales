using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Services.Roles;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Roles;

[Trait("Category", "Integration")]
public sealed class RoleLookupTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public async Task FindRoleAsync_DefaultId_ReturnsNull()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        Assert.Null(await store.FindRoleAsync(default));
    }

    [Theory]
    [InlineData("SysAdmin", "SysAdmin", true)]
    [InlineData("Operator", "Operator", false)]
    [InlineData(null, "", false)]
    public async Task FindRoleAsync_ExistingRole_ReturnsDisplayNameAndProtection(
        string? name, string expectedName, bool expectedProtection)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var role = new IdentityRole { Name = name };
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IRoleAdministrationStore>();

        var result = await store.FindRoleAsync(RoleId.Create(role.Id));

        Assert.NotNull(result);
        Assert.Equal(role.Id, result.Id.Value);
        Assert.Equal(expectedName, result.Name);
        Assert.Equal(expectedProtection, result.IsProtected);
    }
}
