using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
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
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.UpdatePermissions,
                AuditReasonCode.ValidationFailed,
                clientId,
                clientId,
                "Client permissions validation failed.",
                AdminMutationResult.ValidationFailure("Id", "Client ID is required."),
                cancellationToken);

        IReadOnlyList<string> requestedScopes = allowedScopes.ToValues();
        if (requestedScopes.Any(scope => scope.Length > ValidationConstants.MaxScopeNameLength))
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.UpdatePermissions,
                AuditReasonCode.ValidationFailed,
                clientId,
                clientId,
                "Client permissions validation failed.",
                AdminMutationResult.ValidationFailure(
                    "Input.AllowedScopes",
                    $"Scopes cannot exceed {ValidationConstants.MaxScopeNameLength} characters."),
                cancellationToken);

        return await ClientEntityHelper.RunSerializableClientMutationAsync(
            configurationDbContext,
            audit,
            AuditAction.UpdatePermissions,
            clientId,
            operation,
            () => ClientEntityHelper.LoadCompleteClientAsync(configurationDbContext, clientId, false, cancellationToken),
            () => ClientEntityHelper.DenyMutationOutcome(
                AdminMutationResult.NotFoundResult(), "Client permissions validation failed."),
            (client, _) => ApplyClientPermissionsUpdateAsync(client, requestedScopes, cancellationToken),
            cancellationToken);
    }

    private async Task<SerializableMutationOutcome<AdminMutationResult>> ApplyClientPermissionsUpdateAsync(
        Client client,
        IReadOnlyList<string> requestedScopes,
        CancellationToken cancellationToken)
    {
        (List<string>? finalScopes, AdminMutationResult? scopeFailure) =
            await ResolveFinalScopesAsync(client, requestedScopes, cancellationToken);
        if (scopeFailure is not null)
            return ClientEntityHelper.DenyMutationOutcome(scopeFailure, "Client permissions validation failed.");

        Duende.IdentityServer.Models.Client proposed = client.ToModel();
        proposed.AllowedScopes = finalScopes!;
        string? validationError = await ClientEntityHelper.ValidateClientAsync(
            clientConfigurationValidator, proposed, cancellationToken);
        if (validationError is not null)
            return ClientEntityHelper.DenyMutationOutcome(
                AdminMutationResult.ValidationFailure("Input.AllowedScopes", validationError),
                "Client permissions validation failed.");

        ClientEntityHelper.ReplaceCollection(
            client.AllowedScopes, finalScopes!, scope => new ClientScope { Scope = scope });
        return SerializableMutationOutcome<AdminMutationResult>.Commit(
            AdminMutationResult.Success(),
            "Updated allowed scopes");
    }

    private async Task<(List<string>? FinalScopes, AdminMutationResult? Failure)> ResolveFinalScopesAsync(
        Client client,
        IReadOnlyList<string> requestedScopes,
        CancellationToken cancellationToken)
    {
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
            return (null, AdminMutationResult.ValidationFailure(
                "Input.AllowedScopes",
                $"Unknown scope(s): {string.Join(", ", unknownScopes)}."));

        bool isInteractive = IsInteractiveClient(client);
        if (isInteractive && !identityScopeSet.Contains("openid"))
            return (null, AdminMutationResult.ValidationFailure(
                "Input.AllowedScopes",
                "The required 'openid' identity resource is not configured."));

        List<string> finalScopes = isInteractive
            ? requestedScopes.Union(["openid"], StringComparer.Ordinal).ToList()
            : requestedScopes.Where(scope => !identityScopeSet.Contains(scope)).ToList();
        return (finalScopes, null);
    }

    private static bool IsInteractiveClient(Client entity)
    {
        var grantTypes = entity.AllowedGrantTypes.Select(g => g.GrantType).ToList();
        return grantTypes.Count == 0 || grantTypes.Any(g => g != GrantTypeClientCredentials);
    }
}
