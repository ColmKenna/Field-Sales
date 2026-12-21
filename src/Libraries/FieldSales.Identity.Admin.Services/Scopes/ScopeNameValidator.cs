using Duende.IdentityServer.EntityFramework.DbContexts;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Validation;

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
        ResourceNameCollision collision = checkIdentityResourcesFirst
            ? await ResourceNameCollisionChecker.CheckForIdentityResourceAsync(
                configurationDbContext, name, cancellationToken)
            : await ResourceNameCollisionChecker.CheckForApiScopeAsync(
                configurationDbContext, name, cancellationToken);

        string? message = collision switch
        {
            ResourceNameCollision.ApiScope => apiScopeCollisionMessage,
            ResourceNameCollision.IdentityResource => identityResourceCollisionMessage,
            _ => null
        };

        if (message is null)
            return null;

        await audit.DeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision, name, displayName ?? name,
            message, cancellationToken);
        return AdminMutationResult.ConflictResult(string.Empty, message);
    }
}
