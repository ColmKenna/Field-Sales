using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed class ClientTokenSettingsService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator)
    : IClientTokenSettingsService
{
    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.Client);
    private readonly IClientConfigurationValidator clientConfigurationValidator = clientConfigurationValidator;
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;

    public async Task<ClientTokenSettingsModel?> GetClientTokenSettingsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await configurationDbContext.Clients
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        return new ClientTokenSettingsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            AccessTokenLifetime = TokenLifetime.FromSeconds(client.AccessTokenLifetime),
            IdentityTokenLifetime = TokenLifetime.FromSeconds(client.IdentityTokenLifetime),
            RequireConsent = client.RequireConsent,
            AllowOfflineAccess = client.AllowOfflineAccess,
            RefreshToken = new RefreshTokenSettings
            {
                Usage = (TokenUsage)client.RefreshTokenUsage,
                Expiration = (TokenExpiration)client.RefreshTokenExpiration,
                AbsoluteLifetime = TokenLifetime.FromSeconds(client.AbsoluteRefreshTokenLifetime),
                SlidingLifetime = TokenLifetime.FromSeconds(client.SlidingRefreshTokenLifetime)
            }
        };
    }

    public Task<AdminMutationResult> UpdateClientTokenSettingsAsync(ClientId clientId,
        ClientTokenSettingsInputModel input, CancellationToken cancellationToken = default) =>
        audit.RunAsync(
            AuditAction.UpdateTokenSettings,
            clientId.Value,
            clientId.Value,
            operation => UpdateClientTokenSettingsCoreAsync(clientId.Value, input, operation, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientTokenSettingsCoreAsync(string clientId,
        ClientTokenSettingsInputModel input, AuditOperation operation, CancellationToken cancellationToken)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0) errors.AddError("Id", "Client ID is required.");
        if (input is null)
            errors.AddError("Input", "Token settings are required.");
        else
            ValidateTokenSettings(input, errors);

        if (errors.HasErrors)
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.UpdateTokenSettings,
                AuditReasonCode.ValidationFailed,
                clientId,
                clientId,
                "Client token settings validation failed.",
                AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        Client? client = await ClientEntityHelper.LoadCompleteClientAsync(
            configurationDbContext, clientId, true, cancellationToken);
        if (client is null)
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.UpdateTokenSettings,
                AuditReasonCode.NotFound,
                clientId,
                clientId,
                $"Client '{clientId}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        string clientName = client.ClientName ?? clientId;
        operation.TargetName = clientName;

        RefreshTokenSettings refresh = input!.RefreshToken ?? new RefreshTokenSettings();
        Duende.IdentityServer.Models.Client proposed = client.ToModel();
        Propose(proposed, input, refresh);

        string? validationError = await ClientEntityHelper.ValidateClientAsync(
            clientConfigurationValidator, proposed, cancellationToken);
        if (validationError is not null)
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.UpdateTokenSettings,
                AuditReasonCode.ValidationFailed,
                clientId,
                clientName,
                "Client token settings validation failed.",
                AdminMutationResult.ValidationFailure("Input.AccessTokenLifetime", validationError),
                cancellationToken);

        return await SaveTokenSettingsAsync(clientId, clientName, input, refresh, cancellationToken);
    }

    private async Task<AdminMutationResult> SaveTokenSettingsAsync(string clientId, string clientName,
        ClientTokenSettingsInputModel input, RefreshTokenSettings refresh, CancellationToken cancellationToken)
    {
        Client trackedClient = await configurationDbContext.Clients
            .FirstAsync(c => c.ClientId == clientId, cancellationToken);
        ClientTokenSettingsAuditValue oldValues = TokenSettingsOf(trackedClient);
        Apply(trackedClient, input, refresh);

        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await audit.SucceededAsync(
            AuditAction.UpdateTokenSettings,
            clientId,
            clientName,
            "Updated token and consent settings",
            cancellationToken,
            oldValues,
            TokenSettingsOf(trackedClient));

        return AdminMutationResult.Success();
    }

    private static void ValidateTokenSettings(ClientTokenSettingsInputModel input, ValidationErrorDictionary errors)
    {
        if (!input.AccessTokenLifetime.IsValidAccessToken)
            errors.AddError("Input.AccessTokenLifetime",
                $"Access Token Lifetime must be between {ValidationConstants.MinAccessTokenLifetime} and {ValidationConstants.MaxAccessTokenLifetime} seconds.");
        if (!input.IdentityTokenLifetime.IsValidIdentityToken)
            errors.AddError("Input.IdentityTokenLifetime",
                $"Identity Token Lifetime must be between {ValidationConstants.MinIdentityTokenLifetime} and {ValidationConstants.MaxIdentityTokenLifetime} seconds.");

        if (input.AllowOfflineAccess)
        {
            RefreshTokenSettings validatedRefresh = input.RefreshToken ?? new RefreshTokenSettings();
            if (!validatedRefresh.IsAbsoluteLifetimeValid)
                errors.AddError("Input.AbsoluteRefreshTokenLifetime",
                    $"Absolute Refresh Token Lifetime must be between {ValidationConstants.MinRefreshTokenLifetime} and {ValidationConstants.MaxAbsoluteRefreshTokenLifetime} seconds.");

            if (!validatedRefresh.IsSlidingLifetimeValid)
                errors.AddError("Input.SlidingRefreshTokenLifetime",
                    $"Sliding Refresh Token Lifetime must be between {ValidationConstants.MinRefreshTokenLifetime} and {ValidationConstants.MaxSlidingRefreshTokenLifetime} seconds.");

            if (!validatedRefresh.IsSlidingValid)
                errors.AddError("Input.SlidingRefreshTokenLifetime",
                    "Sliding Refresh Token Lifetime cannot exceed the Absolute Refresh Token Lifetime.");
        }
    }

    private static void Propose(Duende.IdentityServer.Models.Client proposed, ClientTokenSettingsInputModel input,
        RefreshTokenSettings refresh)
    {
        proposed.AccessTokenLifetime = input.AccessTokenLifetime.Seconds;
        proposed.IdentityTokenLifetime = input.IdentityTokenLifetime.Seconds;
        proposed.RequireConsent = input.RequireConsent;
        proposed.AllowOfflineAccess = input.AllowOfflineAccess;
        if (input.AllowOfflineAccess)
        {
            proposed.RefreshTokenUsage = refresh.Usage;
            proposed.RefreshTokenExpiration = refresh.Expiration;
            proposed.AbsoluteRefreshTokenLifetime = refresh.AbsoluteLifetime.Seconds;
            proposed.SlidingRefreshTokenLifetime = refresh.SlidingLifetime.Seconds;
        }
    }

    /// <summary>Writes the settings to the stored client. Refresh token settings are left as they are unless offline access is allowed.</summary>
    private static void Apply(Client trackedClient, ClientTokenSettingsInputModel input, RefreshTokenSettings refresh)
    {
        trackedClient.AccessTokenLifetime = input.AccessTokenLifetime.Seconds;
        trackedClient.IdentityTokenLifetime = input.IdentityTokenLifetime.Seconds;
        trackedClient.RequireConsent = input.RequireConsent;
        trackedClient.AllowOfflineAccess = input.AllowOfflineAccess;
        if (input.AllowOfflineAccess)
        {
            trackedClient.RefreshTokenUsage = (int)refresh.Usage;
            trackedClient.RefreshTokenExpiration = (int)refresh.Expiration;
            trackedClient.AbsoluteRefreshTokenLifetime = refresh.AbsoluteLifetime.Seconds;
            trackedClient.SlidingRefreshTokenLifetime = refresh.SlidingLifetime.Seconds;
        }
    }

    private static ClientTokenSettingsAuditValue TokenSettingsOf(Client trackedClient) =>
        new(
            TokenLifetime.FromSeconds(trackedClient.AccessTokenLifetime),
            TokenLifetime.FromSeconds(trackedClient.IdentityTokenLifetime),
            trackedClient.RequireConsent,
            trackedClient.AllowOfflineAccess,
            new RefreshTokenSettings
            {
                Usage = (TokenUsage)trackedClient.RefreshTokenUsage,
                Expiration = (TokenExpiration)trackedClient.RefreshTokenExpiration,
                AbsoluteLifetime = TokenLifetime.FromSeconds(trackedClient.AbsoluteRefreshTokenLifetime),
                SlidingLifetime = TokenLifetime.FromSeconds(trackedClient.SlidingRefreshTokenLifetime)
            });
}
