using System.Data;
using System.Globalization;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Persistence;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed class ClientOverviewService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator,
    TimeProvider timeProvider)
    : IClientOverviewService
{
    public const string DisabledAtPropertyKey = "admin:disabledAt";
    public const int MinimumDisabledDaysBeforeDelete = 90;

    private const string GrantTypeAuthorizationCode = Duende.IdentityModel.OidcConstants.GrantTypes.AuthorizationCode;
    private const string GrantTypeClientCredentials = Duende.IdentityModel.OidcConstants.GrantTypes.ClientCredentials;
    private const string GrantTypeHybrid = "hybrid";
    private const string GrantTypeImplicit = "implicit";
    private const string GrantTypeDeviceCode = "urn:ietf:params:oauth:grant-type:device_code";

    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.Client);

    public async Task<ClientDetailsModel?> GetClientDetailsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty) return null;

        Client? client = await configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.RedirectUris)
            .Include(c => c.AllowedCorsOrigins)
            .Include(c => c.ClientSecrets)
            .Include(c => c.AllowedScopes)
            .Include(c => c.Properties)
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null) return null;

        var grantTypesList = client.AllowedGrantTypes.Select(g => g.GrantType).ToList();
        string grantTypesString = grantTypesList.Count > 0 ? string.Join(", ", grantTypesList) : "None";
        (bool canDelete, string? deleteBlockReason) = EvaluateDeleteEligibility(client, timeProvider.GetUtcNow());

        return new ClientDetailsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            Description = client.Description,
            ClientType = DeriveClientType(client),
            Enabled = client.Enabled,
            RequirePkce = client.RequirePkce,
            RequireClientSecret = client.RequireClientSecret,
            RequireConsent = client.RequireConsent,
            AllowOfflineAccess = client.AllowOfflineAccess,
            AccessTokenLifetime = TokenLifetime.FromSeconds(client.AccessTokenLifetime),
            AllowedGrantTypes = grantTypesString,
            RedirectUrisCount = client.RedirectUris.Count,
            CorsOriginsCount = client.AllowedCorsOrigins.Count,
            SecretsCount = client.ClientSecrets.Count,
            AllowedScopesCount = client.AllowedScopes.Count,
            AllowedScopes = client.AllowedScopes.OrderBy(s => s.Id).Select(s => s.Scope).ToList(),
            CanDelete = canDelete,
            DeleteBlockReason = deleteBlockReason
        };
    }

    public Task<bool> ToggleClientStatusAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        audit.RunAsync(AuditAction.SetEnabled, clientId.Value, clientId.Value,
            operation => ToggleClientStatusCoreAsync(clientId.Value, operation, cancellationToken), cancellationToken);

    public Task<ClientDeleteResult> DeleteClientAsync(ClientId clientId,
        CancellationToken cancellationToken = default) =>
        audit.RunAsync(AuditAction.Delete, clientId.Value, clientId.Value,
            operation => DeleteClientCoreAsync(clientId.Value, operation, cancellationToken), cancellationToken);

    public Task<AdminMutationResult> UpdateClientBasicsAsync(ClientId clientId, string clientName, string? description,
        CancellationToken cancellationToken = default) =>
        audit.RunAsync(AuditAction.UpdateBasics, clientId.Value, clientName ?? clientId.Value,
            operation => UpdateClientBasicsCoreAsync(clientId.Value, clientName ?? string.Empty, description,
                operation, cancellationToken),
            cancellationToken);

    private async Task<bool> ToggleClientStatusCoreAsync(string clientId, AuditOperation operation,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return false;

        string targetName = clientId;
        DateTimeOffset now = timeProvider.GetUtcNow();
        operation.TargetName = targetName;

        var (found, enabled) = await IdentityTransactions.RunAsync(configurationDbContext, IsolationLevel.Serializable,
            async transaction =>
            {
                Client? client = await configurationDbContext.Clients.Include(c => c.Properties)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
                if (client is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return (Found: false, Enabled: false);
                }

                targetName = client.ClientName ?? clientId;
                operation.TargetName = targetName;
                client.Enabled = !client.Enabled;

                ClientProperty? disabledAtProperty =
                    client.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey);
                if (client.Enabled)
                {
                    if (disabledAtProperty is not null) client.Properties.Remove(disabledAtProperty);
                }
                else if (disabledAtProperty is null)
                    client.Properties.Add(new ClientProperty
                        { Key = DisabledAtPropertyKey, Value = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) });

                await configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (Found: true, Enabled: client.Enabled);
            }, cancellationToken);

        if (!found)
        {
            await audit.DeniedAsync(AuditAction.SetEnabled, AuditReasonCode.NotFound, clientId, clientId,
                $"Client '{clientId}' was not found.", cancellationToken);
            return false;
        }

        await audit.SucceededAsync(AuditAction.SetEnabled, clientId, targetName,
            $"Client status changed to {(enabled ? "Enabled" : "Disabled")}", cancellationToken);
        return true;
    }

    private async Task<ClientDeleteResult> DeleteClientCoreAsync(string clientId, AuditOperation operation,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            await audit.DeniedAsync(AuditAction.Delete, AuditReasonCode.NotFound, clientId, clientId,
                "Client not found.", cancellationToken);
            return ClientDeleteResult.Failed("Client not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
        }

        string clientName = clientId;
        DateTimeOffset now = timeProvider.GetUtcNow();
        operation.TargetName = clientName;

        var outcome = await IdentityTransactions.RunAsync(configurationDbContext, IsolationLevel.Serializable,
            async transaction =>
            {
                Client? client = await configurationDbContext.Clients.Include(c => c.Properties)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
                if (client is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return ClientDeleteResult.Failed("Client not found.", AuditReasonCode.NotFound,
                        AdminMutationStatus.NotFound);
                }

                clientName = client.ClientName ?? client.ClientId;
                operation.TargetName = clientName;
                (bool canDelete, string? deleteBlockReason) = EvaluateDeleteEligibility(client, now);
                if (!canDelete)
                {
                    AuditReasonCode reasonCode = client.Enabled
                        ? AuditReasonCode.ClientEnabled
                        : AuditReasonCode.RetentionPeriod;
                    await transaction.RollbackAsync(cancellationToken);
                    return ClientDeleteResult.Failed(deleteBlockReason!, reasonCode);
                }

                configurationDbContext.Clients.Remove(client);
                await configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ClientDeleteResult.Succeeded();
            }, cancellationToken);

        if (!outcome.Success)
        {
            await audit.DeniedAsync(AuditAction.Delete, AuditReasonCode.From(outcome.ReasonCode), clientId, clientName,
                outcome.ErrorMessage!, cancellationToken);
            return outcome;
        }

        await audit.SucceededAsync(AuditAction.Delete, clientId, clientName,
            $"Deleted client '{clientName}'", cancellationToken);
        return outcome;
    }

    private async Task<AdminMutationResult> UpdateClientBasicsCoreAsync(string clientId, string clientName,
        string? description, AuditOperation operation, CancellationToken cancellationToken)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        string trimmedName = clientName?.Trim() ?? string.Empty;
        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        ValidationErrorDictionary errors = ValidateBasicsInput(clientId, trimmedName, trimmedDescription);
        if (errors.HasErrors)
            return await ClientEntityHelper.DenyValidationAsync(audit, AuditAction.UpdateBasics, clientId, trimmedName,
                "Client basics validation failed.", errors, cancellationToken);

        Client? client = await ClientEntityHelper.LoadCompleteClientAsync(
            configurationDbContext, clientId, true, cancellationToken);
        if (client is null)
            return await ClientEntityHelper.DenyNotFoundAsync(
                audit, AuditAction.UpdateBasics, clientId, trimmedName, cancellationToken);

        operation.TargetName = trimmedName;
        Duende.IdentityServer.Models.Client proposed = client.ToModel();
        proposed.ClientName = trimmedName;
        proposed.Description = trimmedDescription;
        string? validationError = await ClientEntityHelper.ValidateClientAsync(
            clientConfigurationValidator, proposed, cancellationToken);
        if (validationError is not null)
            return await ClientEntityHelper.DenyValidationAsync(audit, AuditAction.UpdateBasics, clientId, trimmedName,
                "Client basics validation failed.", "Input.ClientName", validationError, cancellationToken);

        Client trackedClient = await configurationDbContext.Clients.FirstAsync(c => c.ClientId == clientId,
            cancellationToken);
        trackedClient.ClientName = trimmedName;
        trackedClient.Description = trimmedDescription;
        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await audit.SucceededAsync(AuditAction.UpdateBasics, clientId, trimmedName,
            $"Updated basic settings for client '{trimmedName}'", cancellationToken);
        return AdminMutationResult.Success();
    }

    private static ValidationErrorDictionary ValidateBasicsInput(string clientId, string trimmedName,
        string? trimmedDescription)
    {
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0) errors.AddError("Id", "Client ID is required.");
        if (trimmedName.Length == 0)
            errors.AddError("Input.ClientName", "Client Name is required.");
        else if (trimmedName.Length > ValidationConstants.MaxNameLength)
            errors.AddError("Input.ClientName",
                $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters.");
        if (trimmedDescription is not null && trimmedDescription.Length > ValidationConstants.MaxDescriptionLength)
            errors.AddError("Input.Description",
                $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters.");
        return errors;
    }

    private static (bool CanDelete, string? BlockReason) EvaluateDeleteEligibility(Client entity, DateTimeOffset utcNow)
    {
        if (entity.Enabled) return (false, "Client must be disabled before it can be deleted.");

        string? disabledAtValue = entity.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey)?.Value;
        if (!DateTime.TryParse(disabledAtValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out DateTime disabledAt))
            return (false, $"Client must be disabled for at least {MinimumDisabledDaysBeforeDelete} days before it can be deleted.");

        double daysDisabled = (utcNow.UtcDateTime - disabledAt.ToUniversalTime()).TotalDays;
        return daysDisabled < MinimumDisabledDaysBeforeDelete ? DenyRetentionPeriodBlocked(daysDisabled) : (true, null);
    }

    private static (bool CanDelete, string? BlockReason) DenyRetentionPeriodBlocked(double daysDisabled)
    {
        int daysRemaining = MinimumDisabledDaysBeforeDelete - (int)Math.Floor(daysDisabled);
        return (false,
            $"Client has been disabled for {(int)Math.Floor(daysDisabled)} day(s). It can be deleted in {daysRemaining} more day(s) (90-day retention rule).");
    }

    private static string DeriveClientType(Client entity) =>
        entity.AllowedGrantTypes.Select(g => g.GrantType).FirstOrDefault() switch
        {
            null or GrantTypeAuthorizationCode => "SPA with BFF",
            GrantTypeClientCredentials => "Machine to Machine",
            GrantTypeHybrid => "Hybrid App",
            GrantTypeImplicit => "Implicit App",
            GrantTypeDeviceCode => "Device App",
            string grantType => Prettify(grantType)
        };

    private static string Prettify(string grantType) =>
        string.Join(" ", grantType.Replace('_', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w)));
}
