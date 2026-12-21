using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

internal static class ClientEntityHelper
{
    public static async Task<Client?> LoadCompleteClientAsync(
        ConfigurationDbContext configurationDbContext,
        string clientId,
        bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<Client> query = configurationDbContext.Clients
            .AsSplitQuery()
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.PostLogoutRedirectUris)
            .Include(client => client.AllowedCorsOrigins)
            .Include(client => client.AllowedScopes)
            .Include(client => client.ClientSecrets)
            .Include(client => client.Claims)
            .Include(client => client.IdentityProviderRestrictions)
            .Include(client => client.Properties)
            .AsQueryable();

        if (asNoTracking)
            query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);
    }

    public static async Task<string?> ValidateClientAsync(
        IClientConfigurationValidator validator,
        Duende.IdentityServer.Models.Client proposed,
        CancellationToken cancellationToken)
    {
        var validationContext = new ClientConfigurationValidationContext(proposed);
        await validator.ValidateAsync(validationContext, cancellationToken);
        return validationContext.IsValid
            ? null
            : validationContext.ErrorMessage ?? "Invalid client configuration.";
    }

    public static void ReplaceCollection<TValue, TEntity>(
        ICollection<TEntity> target,
        IEnumerable<TValue> values,
        Func<TValue, TEntity> create)
    {
        target.Clear();
        foreach (TValue value in values) target.Add(create(value));
    }

    public static async Task<AdminMutationResult> DenyValidationAsync(
        CategoryAudit audit,
        AuditAction action,
        string clientId,
        string targetName,
        string detail,
        ValidationErrorDictionary errors,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(action, AuditReasonCode.ValidationFailed, clientId, targetName, detail,
            cancellationToken);
        return AdminMutationResult.ValidationFailure(errors);
    }

    public static async Task<AdminMutationResult> DenyValidationAsync(
        CategoryAudit audit,
        AuditAction action,
        string clientId,
        string targetName,
        string detail,
        string field,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(action, AuditReasonCode.ValidationFailed, clientId, targetName, detail,
            cancellationToken);
        return AdminMutationResult.ValidationFailure(field, errorMessage);
    }

    public static async Task<AdminMutationResult> DenyNotFoundAsync(
        CategoryAudit audit,
        AuditAction action,
        string clientId,
        string targetName,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(action, AuditReasonCode.NotFound, clientId, targetName,
            $"Client '{clientId}' was not found.", cancellationToken);
        return AdminMutationResult.NotFoundResult();
    }

    public static async Task<AdminMutationResult> DenyMutationOutcomeAsync(
        CategoryAudit audit,
        AuditAction action,
        string clientId,
        string targetName,
        string fallbackDetail,
        AdminMutationResult outcome,
        CancellationToken cancellationToken)
    {
        AuditReasonCode reason = outcome.Status == AdminMutationStatus.NotFound
            ? AuditReasonCode.NotFound
            : AuditReasonCode.ValidationFailed;
        await audit.DeniedAsync(action, reason, clientId, targetName,
            outcome.ErrorMessage ?? fallbackDetail, cancellationToken);
        return outcome;
    }
}
