using FieldSales.Identity.Presentation;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FieldSales.Identity.Data;

public static partial class AdminBootstrapper
{
    public static async Task BootstrapSysAdminAsync(IServiceProvider services, IConfiguration configuration)
    {
        using IServiceScope scope = services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AdminBootstrapper));

        string? email = configuration["AdminBootstrap:Email"] ?? configuration["Seed:SysAdminEmail"];
        string? password = configuration["AdminBootstrap:Password"] ?? configuration["Seed:SysAdminPassword"];

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            LogBootstrapAbortedMissingCredentials(logger);
            return;
        }

        IdentityResult roleResult = await AdminAccountCreation.EnsureRoleAsync(roleManager, Config.SysAdminRole);
        if (!roleResult.Succeeded)
        {
            LogBootstrapRoleCreationFailed(logger, Config.SysAdminRole, roleResult.Describe(", "));
            return;
        }

        ApplicationUser? existingUser = await userManager.FindByEmailAsync(email);
        if (existingUser != null)
        {
            LogBootstrapSkippedUserExists(logger, email);
            return;
        }

        var (user, result) = await AdminAccountCreation.CreateAsync(userManager, email, "System Administrator", password);
        if (!result.Succeeded)
        {
            LogBootstrapUserCreationFailed(logger, result.Describe(", "));
            return;
        }

        IdentityResult assignment = await userManager.AddToRoleAsync(user, Config.SysAdminRole);
        if (!assignment.Succeeded)
        {
            LogBootstrapRoleAssignmentFailed(logger, Config.SysAdminRole, assignment.Describe(", "));
            return;
        }
        LogBootstrapSucceeded(logger, email);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Admin bootstrap aborted: 'AdminBootstrap:Email' and 'AdminBootstrap:Password' must be configured.")]
    private static partial void LogBootstrapAbortedMissingCredentials(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Admin bootstrap failed to create role '{Role}': {Errors}")]
    private static partial void LogBootstrapRoleCreationFailed(ILogger logger, string role, string errors);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin bootstrap skipped: User '{Email}' already exists. Refusing to alter existing credentials or roles.")]
    private static partial void LogBootstrapSkippedUserExists(ILogger logger, string email);

    [LoggerMessage(Level = LogLevel.Error, Message = "Admin bootstrap failed to create user: {Errors}")]
    private static partial void LogBootstrapUserCreationFailed(ILogger logger, string errors);

    [LoggerMessage(Level = LogLevel.Error, Message = "Admin bootstrap failed to assign role '{Role}': {Errors}")]
    private static partial void LogBootstrapRoleAssignmentFailed(ILogger logger, string role, string errors);

    [LoggerMessage(Level = LogLevel.Information, Message = "Administrator account '{Email}' successfully created via one-time bootstrap.")]
    private static partial void LogBootstrapSucceeded(ILogger logger, string email);
}

