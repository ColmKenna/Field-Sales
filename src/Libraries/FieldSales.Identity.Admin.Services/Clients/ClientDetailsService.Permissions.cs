using FieldSales.Identity.Services.Persistence;
using System.Data;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed partial class ClientDetailsService
{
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
        this.audit.RunAsync(
            AuditAction.UpdatePermissions,
            clientId.Value,
            clientId.Value,
            audit => UpdateClientPermissionsCoreAsync(clientId.Value, allowedScopes ?? ScopeSet.Empty, audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientPermissionsCoreAsync(string clientId, ScopeSet allowedScopes,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        if (clientId.Length == 0)
            return await DenyPermissionsClientIdRequiredAsync(clientId, cancellationToken);

        IReadOnlyList<string> requestedScopes = allowedScopes.ToValues();
        if (requestedScopes.Any(scope => scope.Length > ValidationConstants.MaxScopeNameLength))
            return await DenyPermissionsScopeTooLongAsync(clientId, cancellationToken);

        audit.TargetName = clientId;

        AdminMutationResult outcome = await IdentityTransactions.RunAsync(configurationDbContext, IsolationLevel.Serializable,
            async transaction =>
            {
                AdminMutationResult result = await ApplyClientPermissionsUpdateAsync(
                    clientId, requestedScopes, audit, cancellationToken);
                if (!result.Succeeded)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return result;
                }

                await transaction.CommitAsync(cancellationToken);
                return result;
            }, cancellationToken);

        string targetName = audit.TargetName ?? clientId;
        if (!outcome.Succeeded)
            return await DenyPermissionsFailedAsync(clientId, targetName, outcome, cancellationToken);

        await this.audit.SucceededAsync(AuditAction.UpdatePermissions, clientId, targetName,
            "Updated allowed scopes", cancellationToken);
        return outcome;
    }

    private async Task<AdminMutationResult> ApplyClientPermissionsUpdateAsync(
        string clientId,
        IReadOnlyList<string> requestedScopes,
        AuditOperation audit,
        CancellationToken cancellationToken)
    {
        Client? client = await LoadCompleteClientAsync(clientId, false, cancellationToken);
        if (client is null)
            return AdminMutationResult.NotFoundResult();

        audit.TargetName = client.ClientName ?? clientId;

        (List<string>? finalScopes, AdminMutationResult? scopeFailure) =
            await ResolveFinalScopesAsync(client, requestedScopes, cancellationToken);
        if (scopeFailure is not null)
            return scopeFailure;

        Duende.IdentityServer.Models.Client proposed = client.ToModel();
        proposed.AllowedScopes = finalScopes!;
        string? validationError = await ValidateClientAsync(proposed, cancellationToken);
        if (validationError is not null)
            return AdminMutationResult.ValidationFailure("Input.AllowedScopes", validationError);

        ReplaceCollection(client.AllowedScopes, finalScopes!, scope => new ClientScope { Scope = scope });
        await configurationDbContext.SaveChangesAsync(cancellationToken);
        return AdminMutationResult.Success();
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
            ? requestedScopes.Union(new[] { "openid" }, StringComparer.Ordinal).ToList()
            : requestedScopes.Where(scope => !identityScopeSet.Contains(scope)).ToList();
        return (finalScopes, null);
    }

    private async Task<AdminMutationResult> DenyPermissionsClientIdRequiredAsync(string clientId, CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.UpdatePermissions, AuditReasonCode.ValidationFailed, clientId, clientId,
            "Client permissions validation failed.", cancellationToken);
        return AdminMutationResult.ValidationFailure("Id", "Client ID is required.");
    }

    private async Task<AdminMutationResult> DenyPermissionsScopeTooLongAsync(string clientId, CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.UpdatePermissions, AuditReasonCode.ValidationFailed, clientId, clientId,
            "Client permissions validation failed.", cancellationToken);
        return AdminMutationResult.ValidationFailure(
            "Input.AllowedScopes",
            $"Scopes cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");
    }

    private async Task<AdminMutationResult> DenyPermissionsFailedAsync(
        string clientId, string targetName, AdminMutationResult outcome, CancellationToken cancellationToken)
    {
        AuditReasonCode reason = outcome.Status == AdminMutationStatus.NotFound
            ? AuditReasonCode.NotFound
            : AuditReasonCode.ValidationFailed;
        await audit.DeniedAsync(AuditAction.UpdatePermissions, reason, clientId, targetName,
            outcome.ErrorMessage ?? "Client permissions validation failed.", cancellationToken);
        return outcome;
    }
}
