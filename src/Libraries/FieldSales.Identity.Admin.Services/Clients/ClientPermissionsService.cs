using System.Data;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Persistence;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed class ClientPermissionsService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator)
    : IClientPermissionsService
{
    private const string GrantTypeClientCredentials = Duende.IdentityModel.OidcConstants.GrantTypes.ClientCredentials;

    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.Client);
    private readonly IClientConfigurationValidator clientConfigurationValidator = clientConfigurationValidator;
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;

    public async Task<ClientPermissionsModel?> GetClientPermissionsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.AllowedScopes)
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        bool isInteractive = IsInteractiveClient(client);

        List<string> identityScopes = await configurationDbContext.IdentityResources
            .AsNoTracking()
            .Select(i => i.Name)
            .OrderBy(n => n)
            .ToListAsync(cancellationToken);

        List<string> apiScopes = await configurationDbContext.ApiScopes
            .AsNoTracking()
            .Select(a => a.Name)
            .OrderBy(n => n)
            .ToListAsync(cancellationToken);

        return new ClientPermissionsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            IsInteractive = isInteractive,
            AllowedScopes = client.AllowedScopes.OrderBy(s => s.Id).Select(s => s.Scope).ToList(),
            AvailableIdentityScopes = isInteractive ? identityScopes : [],
            AvailableApiScopes = apiScopes
        };
    }

    public Task<AdminMutationResult> UpdateClientPermissionsAsync(ClientId clientId, ScopeSet allowedScopes,
        CancellationToken cancellationToken = default) =>
        audit.RunAsync(
            AuditAction.UpdatePermissions,
            clientId.Value,
            clientId.Value,
            operation => UpdateClientPermissionsCoreAsync(clientId.Value, allowedScopes ?? ScopeSet.Empty, operation,
                cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientPermissionsCoreAsync(string clientId, ScopeSet allowedScopes,
        AuditOperation operation, CancellationToken cancellationToken)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        if (clientId.Length == 0)
            return await ClientEntityHelper.DenyValidationAsync(audit, AuditAction.UpdatePermissions, clientId,
                clientId, "Client permissions validation failed.", "Id", "Client ID is required.", cancellationToken);

        IReadOnlyList<string> requestedScopes = allowedScopes.ToValues();
        if (requestedScopes.Any(scope => scope.Length > ValidationConstants.MaxScopeNameLength))
            return await ClientEntityHelper.DenyValidationAsync(audit, AuditAction.UpdatePermissions, clientId,
                clientId, "Client permissions validation failed.", "Input.AllowedScopes",
                $"Scopes cannot exceed {ValidationConstants.MaxScopeNameLength} characters.", cancellationToken);

        string targetName = clientId;
        operation.TargetName = targetName;

        var outcome = await IdentityTransactions.RunAsync(configurationDbContext, IsolationLevel.Serializable,
            async transaction =>
            {
                Client? client = await ClientEntityHelper.LoadCompleteClientAsync(
                    configurationDbContext, clientId, false, cancellationToken);
                if (client is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return AdminMutationResult.NotFoundResult();
                }

                targetName = client.ClientName ?? clientId;
                operation.TargetName = targetName;

                var identityScopeSet = new HashSet<string>(
                    await configurationDbContext.IdentityResources.AsNoTracking()
                        .Select(resource => resource.Name).ToListAsync(cancellationToken),
                    StringComparer.Ordinal);
                var apiScopeSet = new HashSet<string>(
                    await configurationDbContext.ApiScopes.AsNoTracking()
                        .Select(scope => scope.Name).ToListAsync(cancellationToken),
                    StringComparer.Ordinal);
                var unknownScopes = requestedScopes
                    .Where(scope => !identityScopeSet.Contains(scope) && !apiScopeSet.Contains(scope))
                    .ToList();
                if (unknownScopes.Count > 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return AdminMutationResult.ValidationFailure(
                        "Input.AllowedScopes",
                        $"Unknown scope(s): {string.Join(", ", unknownScopes)}.");
                }

                bool isInteractive = IsInteractiveClient(client);
                List<string> finalScopes = isInteractive
                    ? requestedScopes.Union(["openid"], StringComparer.Ordinal).ToList()
                    : requestedScopes.Where(scope => !identityScopeSet.Contains(scope)).ToList();
                if (isInteractive && !identityScopeSet.Contains("openid"))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return AdminMutationResult.ValidationFailure(
                        "Input.AllowedScopes",
                        "The required 'openid' identity resource is not configured.");
                }

                Duende.IdentityServer.Models.Client proposed = client.ToModel();
                proposed.AllowedScopes = finalScopes;
                string? validationError = await ClientEntityHelper.ValidateClientAsync(
                    clientConfigurationValidator, proposed, cancellationToken);
                if (validationError is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return AdminMutationResult.ValidationFailure("Input.AllowedScopes", validationError);
                }

                ClientEntityHelper.ReplaceCollection(
                    client.AllowedScopes, finalScopes, scope => new ClientScope { Scope = scope });
                await configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return AdminMutationResult.Success();
            }, cancellationToken);

        if (!outcome.Succeeded)
            return await ClientEntityHelper.DenyMutationOutcomeAsync(audit, AuditAction.UpdatePermissions, clientId,
                targetName, "Client permissions validation failed.", outcome, cancellationToken);

        await audit.SucceededAsync(AuditAction.UpdatePermissions, clientId, targetName,
            "Updated allowed scopes", cancellationToken);
        return outcome;
    }

    private static bool IsInteractiveClient(Client entity)
    {
        var grantTypes = entity.AllowedGrantTypes.Select(g => g.GrantType).ToList();
        return grantTypes.Count == 0 || grantTypes.Any(g => g != GrantTypeClientCredentials);
    }
}
