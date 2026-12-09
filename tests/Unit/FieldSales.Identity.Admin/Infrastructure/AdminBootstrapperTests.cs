using FieldSales.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

[Trait("Category", "Unit")]
public sealed class AdminBootstrapperTests
{
    private static Mock<UserManager<ApplicationUser>> CreateUserManager() => new(
        Mock.Of<IUserStore<ApplicationUser>>(),
        null!, null!, null!, null!, null!, null!, null!, null!);

    private static Mock<RoleManager<IdentityRole>> CreateRoleManager() => new(
        Mock.Of<IRoleStore<IdentityRole>>(), null!, null!, null!, null!);

    [Theory]
    [InlineData(null, "Password123!")]
    [InlineData(" ", "Password123!")]
    [InlineData("admin@sales.local", null)]
    [InlineData("admin@sales.local", " ")]
    public async Task Should_AbortWithoutTouchingIdentity_When_EmailOrPasswordIsMissing(string? email, string? password)
    {
        var users = CreateUserManager();
        var roles = CreateRoleManager();
        using ServiceProvider services = new ServiceCollection()
            .AddSingleton(users.Object)
            .AddSingleton(roles.Object)
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .BuildServiceProvider();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AdminBootstrap:Email"] = email,
                ["AdminBootstrap:Password"] = password
            })
            .Build();

        await AdminBootstrapper.BootstrapSysAdminAsync(services, configuration);

        roles.Verify(r => r.RoleExistsAsync(It.IsAny<string>()), Times.Never);
        users.Verify(u => u.FindByEmailAsync(It.IsAny<string>()), Times.Never);
        users.Verify(u => u.CreateAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Should_FallbackToSeedCredentialsAndCreateSysAdmin_When_AdminBootstrapKeysAreAbsent()
    {
        const string email = "seed-admin@sales.local";
        const string password = "SeedPassword123!";
        var users = CreateUserManager();
        var roles = CreateRoleManager();
        roles.Setup(r => r.RoleExistsAsync(Config.SysAdminRole)).ReturnsAsync(false);
        roles.Setup(r => r.CreateAsync(It.Is<IdentityRole>(role => role.Name == Config.SysAdminRole)))
            .ReturnsAsync(IdentityResult.Success);
        users.Setup(u => u.FindByEmailAsync(email)).ReturnsAsync((ApplicationUser?)null);
        users.Setup(u => u.CreateAsync(It.Is<ApplicationUser>(user => user.Email == email), password))
            .ReturnsAsync(IdentityResult.Success);
        users.Setup(u => u.AddToRoleAsync(It.Is<ApplicationUser>(user => user.Email == email), Config.SysAdminRole))
            .ReturnsAsync(IdentityResult.Success);
        using ServiceProvider services = new ServiceCollection()
            .AddSingleton(users.Object)
            .AddSingleton(roles.Object)
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .BuildServiceProvider();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seed:SysAdminEmail"] = email,
                ["Seed:SysAdminPassword"] = password
            })
            .Build();

        await AdminBootstrapper.BootstrapSysAdminAsync(services, configuration);

        roles.Verify(r => r.CreateAsync(It.Is<IdentityRole>(role => role.Name == Config.SysAdminRole)), Times.Once);
        users.Verify(u => u.CreateAsync(It.Is<ApplicationUser>(user => user.Email == email), password), Times.Once);
        users.Verify(u => u.AddToRoleAsync(It.Is<ApplicationUser>(user => user.Email == email), Config.SysAdminRole), Times.Once);
    }

    [Fact]
    public async Task Should_NotAssignRole_When_UserCreationFails()
    {
        const string email = "admin@sales.local";
        const string password = "Weak";
        var users = CreateUserManager();
        var roles = CreateRoleManager();
        roles.Setup(r => r.RoleExistsAsync(Config.SysAdminRole)).ReturnsAsync(true);
        users.Setup(u => u.FindByEmailAsync(email)).ReturnsAsync((ApplicationUser?)null);
        users.Setup(u => u.CreateAsync(It.IsAny<ApplicationUser>(), password))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Password too weak" }));
        using ServiceProvider services = new ServiceCollection()
            .AddSingleton(users.Object)
            .AddSingleton(roles.Object)
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .BuildServiceProvider();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AdminBootstrap:Email"] = email,
                ["AdminBootstrap:Password"] = password
            })
            .Build();

        await AdminBootstrapper.BootstrapSysAdminAsync(services, configuration);

        users.Verify(u => u.CreateAsync(It.IsAny<ApplicationUser>(), password), Times.Once);
        users.Verify(u => u.AddToRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
    }
}
