using System.Globalization;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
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

        DateTimeOffset now = timeProvider.GetUtcNow();

        return await ClientEntityHelper.RunSerializableClientMutationAsync(
            configurationDbContext,
            audit,
            AuditAction.SetEnabled,
            clientId,
            operation,
            () => configurationDbContext.Clients
                .Include(c => c.Properties)
                .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken),
            () => SerializableMutationOutcome<bool>.Deny(
                false,
                AuditReasonCode.NotFound,
                $"Client '{clientId}' was not found."),
            (client, _) =>
            {
                client.Enabled = !client.Enabled;

                ClientProperty? disabledAtProperty =
                    client.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey);
                if (client.Enabled)
                {
                    if (disabledAtProperty is not null) client.Properties.Remove(disabledAtProperty);
                }
                else if (disabledAtProperty is null)
                    client.Properties.Add(new ClientProperty
                    {
                        Key = DisabledAtPropertyKey,
                        Value = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
                    });

                return Task.FromResult(SerializableMutationOutcome<bool>.Commit(
                    true,
                    $"Client status changed to {(client.Enabled ? "Enabled" : "Disabled")}"));
            },
            cancellationToken);
    }

    private async Task<ClientDeleteResult> DeleteClientCoreAsync(string clientId, AuditOperation operation,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.Delete,
                AuditReasonCode.NotFound,
                clientId,
                clientId,
                "Client not found.",
                ClientDeleteResult.Failed("Client not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                cancellationToken);

        DateTimeOffset now = timeProvider.GetUtcNow();

        return await ClientEntityHelper.RunSerializableClientMutationAsync(
            configurationDbContext,
            audit,
            AuditAction.Delete,
            clientId,
            operation,
            () => configurationDbContext.Clients
                .Include(c => c.Properties)
                .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken),
            () => SerializableMutationOutcome<ClientDeleteResult>.Deny(
                ClientDeleteResult.Failed("Client not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                AuditReasonCode.NotFound,
                "Client not found."),
            (client, targetName) =>
            {
                (bool canDelete, string? deleteBlockReason) = EvaluateDeleteEligibility(client, now);
                if (!canDelete)
                {
                    AuditReasonCode reasonCode = client.Enabled
                        ? AuditReasonCode.ClientEnabled
                        : AuditReasonCode.RetentionPeriod;

                    return Task.FromResult(SerializableMutationOutcome<ClientDeleteResult>.Deny(
                        ClientDeleteResult.Failed(deleteBlockReason!, reasonCode),
                        reasonCode,
                        deleteBlockReason!));
                }

                configurationDbContext.Clients.Remove(client);
                return Task.FromResult(SerializableMutationOutcome<ClientDeleteResult>.Commit(
                    ClientDeleteResult.Succeeded(),
                    $"Deleted client '{targetName}'"));
            },
            cancellationToken);
    }

    private async Task<AdminMutationResult> UpdateClientBasicsCoreAsync(string clientId, string clientName,
        string? description, AuditOperation operation, CancellationToken cancellationToken)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        string trimmedName = clientName?.Trim() ?? string.Empty;
        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        ValidationErrorDictionary errors = ValidateBasicsInput(clientId, trimmedName, trimmedDescription);
        if (errors.HasErrors)
            return await ClientEntityHelper.DenyAsync(audit, AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed,
                clientId, trimmedName, "Client basics validation failed.", AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        Client? client = await ClientEntityHelper.LoadCompleteClientAsync(
            configurationDbContext, clientId, true, cancellationToken);
        if (client is null)
            return await ClientEntityHelper.DenyAsync(audit, AuditAction.UpdateBasics, AuditReasonCode.NotFound,
                clientId, trimmedName, $"Client '{clientId}' was not found.", AdminMutationResult.NotFoundResult(),
                cancellationToken);

        operation.TargetName = trimmedName;
        Duende.IdentityServer.Models.Client proposed = client.ToModel();
        proposed.ClientName = trimmedName;
        proposed.Description = trimmedDescription;
        string? validationError = await ClientEntityHelper.ValidateClientAsync(
            clientConfigurationValidator, proposed, cancellationToken);
        if (validationError is not null)
            return await ClientEntityHelper.DenyAsync(audit, AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed,
                clientId, trimmedName, "Client basics validation failed.",
                AdminMutationResult.ValidationFailure("Input.ClientName", validationError), cancellationToken);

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
