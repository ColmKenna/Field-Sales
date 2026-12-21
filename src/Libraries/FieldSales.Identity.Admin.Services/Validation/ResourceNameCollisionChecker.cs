using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.Validation;

internal enum ResourceNameCollision
{
    None,
    ApiScope,
    IdentityResource
}

internal static class ResourceNameCollisionChecker
{
    public static async Task<ResourceNameCollision> CheckForApiScopeAsync(
        ConfigurationDbContext configurationDbContext,
        string name,
        CancellationToken cancellationToken)
    {
        if (await ApiScopeExistsAsync(configurationDbContext, name, cancellationToken))
            return ResourceNameCollision.ApiScope;

        if (await IdentityResourceExistsAsync(configurationDbContext, name, cancellationToken))
            return ResourceNameCollision.IdentityResource;

        return ResourceNameCollision.None;
    }

    public static async Task<ResourceNameCollision> CheckForIdentityResourceAsync(
        ConfigurationDbContext configurationDbContext,
        string name,
        CancellationToken cancellationToken)
    {
        if (await IdentityResourceExistsAsync(configurationDbContext, name, cancellationToken))
            return ResourceNameCollision.IdentityResource;

        if (await ApiScopeExistsAsync(configurationDbContext, name, cancellationToken))
            return ResourceNameCollision.ApiScope;

        return ResourceNameCollision.None;
    }

    private static Task<bool> ApiScopeExistsAsync(
        ConfigurationDbContext configurationDbContext,
        string name,
        CancellationToken cancellationToken) =>
        configurationDbContext.ApiScopes
            .AsNoTracking()
            .AnyAsync(s => s.Name == name, cancellationToken);

    private static Task<bool> IdentityResourceExistsAsync(
        ConfigurationDbContext configurationDbContext,
        string name,
        CancellationToken cancellationToken) =>
        configurationDbContext.IdentityResources
            .AsNoTracking()
            .AnyAsync(r => r.Name == name, cancellationToken);
}
