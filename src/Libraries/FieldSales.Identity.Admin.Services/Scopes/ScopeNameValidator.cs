using Duende.IdentityServer.EntityFramework.DbContexts;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.Scopes;

internal static class ScopeNameValidator
{
    public static async Task<AdminMutationResult?> ValidateFormatAsync(
        CategoryAudit audit,
        string name,
        string? displayName,
        string subjectLabel,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            string message = $"{subjectLabel} is required.";
            await audit.DeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, name, displayName ?? name,
                message, cancellationToken);
            return AdminMutationResult.ValidationFailure(string.Empty, message);
        }

        if (!ScopeValidationHelper.IsValidScopeName(name))
        {
            string message = $"{subjectLabel} contains invalid characters. Spaces are not allowed.";
            await audit.DeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, name, displayName ?? name,
                message, cancellationToken);
            return AdminMutationResult.ValidationFailure(string.Empty, message);
        }

        return null;
    }

    public static async Task<AdminMutationResult?> ValidateUniqueAcrossTablesAsync(
        ConfigurationDbContext configurationDbContext,
        CategoryAudit audit,
        string name,
        string? displayName,
        bool checkIdentityResourcesFirst,
        string apiScopeCollisionMessage,
        string identityResourceCollisionMessage,
        CancellationToken cancellationToken)
    {
        if (checkIdentityResourcesFirst)
        {
            if (await CheckIdentityResourcesAsync(configurationDbContext, audit, name, displayName,
                    identityResourceCollisionMessage, cancellationToken) is { } resourceCollision)
                return resourceCollision;

            return await CheckApiScopesAsync(configurationDbContext, audit, name, displayName,
                apiScopeCollisionMessage, cancellationToken);
        }

        if (await CheckApiScopesAsync(configurationDbContext, audit, name, displayName,
                apiScopeCollisionMessage, cancellationToken) is { } scopeCollision)
            return scopeCollision;

        return await CheckIdentityResourcesAsync(configurationDbContext, audit, name, displayName,
            identityResourceCollisionMessage, cancellationToken);
    }

    private static async Task<AdminMutationResult?> CheckApiScopesAsync(
        ConfigurationDbContext configurationDbContext,
        CategoryAudit audit,
        string name,
        string? displayName,
        string message,
        CancellationToken cancellationToken)
    {
        bool exists = await configurationDbContext.ApiScopes
            .AsNoTracking()
            .AnyAsync(s => s.Name == name, cancellationToken);

        return exists
            ? await DenyNameCollisionAsync(audit, name, displayName, message, cancellationToken)
            : null;
    }

    private static async Task<AdminMutationResult?> CheckIdentityResourcesAsync(
        ConfigurationDbContext configurationDbContext,
        CategoryAudit audit,
        string name,
        string? displayName,
        string message,
        CancellationToken cancellationToken)
    {
        bool exists = await configurationDbContext.IdentityResources
            .AsNoTracking()
            .AnyAsync(r => r.Name == name, cancellationToken);

        return exists
            ? await DenyNameCollisionAsync(audit, name, displayName, message, cancellationToken)
            : null;
    }

    private static async Task<AdminMutationResult> DenyNameCollisionAsync(
        CategoryAudit audit,
        string name,
        string? displayName,
        string message,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision, name, displayName ?? name,
            message, cancellationToken);
        return AdminMutationResult.ConflictResult(string.Empty, message);
    }
}
