using FieldSales.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

[Trait("Category", "Integration")]
public class AdminBootstrapTests
{
    private const string BootstrappedAdminEmail = "admin@sales.local";

    [Fact]
    public async Task DeletedAdmin_IsNotResurrectedOnHostStartup()
    {
        string dbPath = CreateTempDbPath();
        try
        {
            using (var firstHost = new AdminWebFactory($"Data Source={dbPath}"))
            {
                using HttpClient _ = firstHost.CreateClient();
                await AdminBootstrapper.BootstrapSysAdminAsync(
                    firstHost.Services,
                    firstHost.Services.GetRequiredService<IConfiguration>());

                using IServiceScope scope = firstHost.Services.CreateScope();
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                ApplicationUser? admin = await userManager.FindByEmailAsync(BootstrappedAdminEmail);
                Assert.NotNull(admin);
                Assert.True(await userManager.IsInRoleAsync(admin, Config.SysAdminRole));

                IdentityResult deleteResult = await userManager.DeleteAsync(admin);
                Assert.True(deleteResult.Succeeded);
                Assert.Null(await userManager.FindByEmailAsync(BootstrappedAdminEmail));
            }

            using (var secondHost = new AdminWebFactory($"Data Source={dbPath}"))
            {
                using HttpClient _ = secondHost.CreateClient();
                using IServiceScope secondScope = secondHost.Services.CreateScope();
                var secondUserManager = secondScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                Assert.Null(await secondUserManager.FindByEmailAsync(BootstrappedAdminEmail));
            }
        }
        finally
        {
            CleanupTempDb(dbPath);
        }
    }

    [Fact]
    public async Task DemotedAdmin_IsNotRePromotedOnHostStartup()
    {
        string dbPath = CreateTempDbPath();
        try
        {
            using (var firstHost = new AdminWebFactory($"Data Source={dbPath}"))
            {
                using HttpClient _ = firstHost.CreateClient();
                await AdminBootstrapper.BootstrapSysAdminAsync(
                    firstHost.Services,
                    firstHost.Services.GetRequiredService<IConfiguration>());

                using IServiceScope scope = firstHost.Services.CreateScope();
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                ApplicationUser? admin = await userManager.FindByEmailAsync(BootstrappedAdminEmail);
                Assert.NotNull(admin);

                IdentityResult demoteResult = await userManager.RemoveFromRoleAsync(admin, Config.SysAdminRole);
                Assert.True(demoteResult.Succeeded);
                Assert.False(await userManager.IsInRoleAsync(admin, Config.SysAdminRole));
            }

            using (var secondHost = new AdminWebFactory($"Data Source={dbPath}"))
            {
                using HttpClient _ = secondHost.CreateClient();
                await AdminBootstrapper.BootstrapSysAdminAsync(
                    secondHost.Services,
                    secondHost.Services.GetRequiredService<IConfiguration>());

                using IServiceScope secondScope = secondHost.Services.CreateScope();
                var secondUserManager = secondScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                ApplicationUser? reloadedUser = await secondUserManager.FindByEmailAsync(BootstrappedAdminEmail);
                Assert.NotNull(reloadedUser);
                Assert.False(await secondUserManager.IsInRoleAsync(reloadedUser, Config.SysAdminRole));
            }
        }
        finally
        {
            CleanupTempDb(dbPath);
        }
    }

    private static string CreateTempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"field-sales-bootstrap-{Guid.NewGuid():N}.db");

    private static void CleanupTempDb(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (string file in new[] { path, $"{path}-wal", $"{path}-shm" })
            if (File.Exists(file))
                File.Delete(file);
    }
}

