using FieldSales.Identity.Services.Persistence;
using System.Data;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientAuthenticationModel?> GetClientAuthenticationAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.RedirectUris)
            .Include(c => c.PostLogoutRedirectUris)
            .Include(c => c.AllowedCorsOrigins)
            .Include(c => c.Properties)
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        var grantTypes = client.AllowedGrantTypes.Select(g => g.GrantType).OrderBy(g => g, StringComparer.Ordinal)
            .ToList();
        (bool hasDrifted, string? driftDetails) = EvaluatePresetDrift(client, grantTypes);

        return new ClientAuthenticationModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            RequirePkce = client.RequirePkce,
            RequireClientSecret = client.RequireClientSecret,
            GrantTypes = grantTypes,
            RedirectUris = client.RedirectUris.OrderBy(u => u.Id).Select(u => u.RedirectUri).ToList(),
            PostLogoutRedirectUris = client.PostLogoutRedirectUris.OrderBy(u => u.Id)
                .Select(u => u.PostLogoutRedirectUri).ToList(),
            AllowedCorsOrigins = client.AllowedCorsOrigins.OrderBy(o => o.Id).Select(o => o.Origin).ToList(),
            FrontChannelLogoutUri = client.FrontChannelLogoutUri,
            FrontChannelLogoutSessionRequired = client.FrontChannelLogoutSessionRequired,
            BackChannelLogoutUri = client.BackChannelLogoutUri,
            BackChannelLogoutSessionRequired = client.BackChannelLogoutSessionRequired,
            HasDrifted = hasDrifted,
            DriftDetails = driftDetails
        };
    }

    public Task<AdminMutationResult> UpdateClientAuthenticationAsync(ClientId clientId,
        ClientAuthenticationInputModel input, CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.UpdateAuthentication,
            clientId.Value,
            clientId.Value,
            audit => UpdateClientAuthenticationCoreAsync(clientId.Value, input, audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientAuthenticationCoreAsync(string clientId,
        ClientAuthenticationInputModel input, AuditOperation audit, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0) errors.AddError("Id", "Client ID is required.");

        if (input is null)
        {
            errors.AddError("Input", "Authentication settings are required.");
            input = new ClientAuthenticationInputModel();
        }

        AuthenticationLists lists = ReadAuthenticationLists(input, errors);

        if (errors.HasErrors)
            return await DenyAuthenticationValidationFailureAsync(clientId, errors, cancellationToken);

        string targetName = clientId;
        audit.TargetName = targetName;

        var outcome = await IdentityTransactions.RunAsync(configurationDbContext, IsolationLevel.Serializable, async transaction =>
        {
            Client? client = await LoadCompleteClientAsync(clientId, false, cancellationToken);
            if (client is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return AdminMutationResult.NotFoundResult();
            }

            targetName = client.ClientName ?? clientId;

            audit.TargetName = targetName;
            Duende.IdentityServer.Models.Client proposed = client.ToModel();
            Propose(proposed, input, lists);
            string? validationError = await ValidateClientAsync(proposed, cancellationToken);
            if (validationError is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return AdminMutationResult.ValidationFailure("Input.GrantTypes", validationError);
            }

            Apply(client, input, lists);
            await configurationDbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return AdminMutationResult.Success();
        }, cancellationToken);

        if (!outcome.Succeeded)
            return await DenyAuthenticationFailedAsync(clientId, targetName, outcome, cancellationToken);

        await this.audit.SucceededAsync(AuditAction.UpdateAuthentication, clientId, targetName,
            "Updated authentication settings", cancellationToken);
        return outcome;
    }

    /// <summary>The lists an admin entered, trimmed and de-duplicated.</summary>
    private sealed record AuthenticationLists(List<string> GrantTypes, List<string> RedirectUris,
        List<string> PostLogoutUris, List<string> CorsOrigins);

    /// <summary>Tidies the entered lists and records every rule the input breaks.</summary>
    private static AuthenticationLists ReadAuthenticationLists(ClientAuthenticationInputModel input, ValidationErrorDictionary errors)
    {
        List<string> grantTypes = ReadGrantTypes(input.GrantTypes, errors);
        List<string> redirectUris = ReadHttpUris(
            input.RedirectUris,
            ValidationConstants.MaxClientRedirectUriLength,
            "Input.RedirectUris",
            "Each Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.",
            errors);
        List<string> postLogoutUris = ReadHttpUris(
            input.PostLogoutRedirectUris,
            ValidationConstants.MaxClientPostLogoutRedirectUriLength,
            "Input.PostLogoutRedirectUris",
            "Each Post-Logout Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.",
            errors);
        List<string> corsOrigins = ReadCorsOrigins(input.CorsOrigins, errors);

        ValidateOptionalLogoutUri(
            input.FrontChannelLogoutUri,
            "Input.FrontChannelLogoutUri",
            "Front-channel logout URI must be an absolute HTTP or HTTPS URL within the configured length limit.",
            errors);
        ValidateOptionalLogoutUri(
            input.BackChannelLogoutUri,
            "Input.BackChannelLogoutUri",
            "Back-channel logout URI must be an absolute HTTP or HTTPS URL within the configured length limit.",
            errors);

        return new(grantTypes, redirectUris, postLogoutUris, corsOrigins);
    }

    private static List<string> NormalizeDistinct(IEnumerable<string>? values) =>
        values?
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];

    private static List<string> ReadGrantTypes(IEnumerable<string>? raw, ValidationErrorDictionary errors)
    {
        List<string> grantTypes = NormalizeDistinct(raw);
        if (grantTypes.Count == 0)
            errors.AddError("Input.GrantTypes", "At least one grant type must be selected.");
        else if (grantTypes.Any(grantType => grantType.Length > ValidationConstants.MaxGrantTypeLength))
            errors.AddError("Input.GrantTypes",
                $"Grant types cannot exceed {ValidationConstants.MaxGrantTypeLength} characters.");
        return grantTypes;
    }

    private static List<string> ReadHttpUris(IEnumerable<string>? raw, int maxLength, string field, string message,
        ValidationErrorDictionary errors)
    {
        List<string> uris = NormalizeDistinct(raw);
        if (uris.Any(uri => !UriValidationHelper.IsValidHttpOrHttpsUri(uri, maxLength)))
            errors.AddError(field, message);
        return uris;
    }

    private static List<string> ReadCorsOrigins(IEnumerable<string>? raw, ValidationErrorDictionary errors)
    {
        List<string> rawCorsOrigins = raw?
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Select(o => o.Trim())
            .ToList() ?? [];
        var corsOrigins = new List<string>();
        foreach (string origin in rawCorsOrigins)
        {
            if (!UriValidationHelper.TryNormalizeCorsOrigin(origin, ValidationConstants.MaxClientCorsOriginLength,
                    out string normalizedOrigin))
            {
                errors.AddError("Input.CorsOrigins",
                    "Each CORS Origin must contain only an HTTP or HTTPS scheme, host, and optional port.");
                break;
            }

            if (!corsOrigins.Contains(normalizedOrigin, StringComparer.OrdinalIgnoreCase))
                corsOrigins.Add(normalizedOrigin);
        }
        return corsOrigins;
    }

    private static void ValidateOptionalLogoutUri(string? uri, string field, string message,
        ValidationErrorDictionary errors)
    {
        if (!string.IsNullOrWhiteSpace(uri) &&
            !UriValidationHelper.IsValidHttpOrHttpsUri(uri, ValidationConstants.MaxLogoutUriLength))
            errors.AddError(field, message);
    }

    private static void Propose(Duende.IdentityServer.Models.Client proposed, ClientAuthenticationInputModel input,
        AuthenticationLists lists)
    {
        proposed.RequirePkce = input.RequirePkce;
        proposed.RequireClientSecret = input.RequireClientSecret;
        proposed.AllowedGrantTypes = lists.GrantTypes;
        proposed.RedirectUris = lists.RedirectUris;
        proposed.PostLogoutRedirectUris = lists.PostLogoutUris;
        proposed.AllowedCorsOrigins = lists.CorsOrigins;
        proposed.FrontChannelLogoutUri = input.FrontChannelLogoutUri;
        proposed.FrontChannelLogoutSessionRequired = input.FrontChannelLogoutSessionRequired;
        proposed.BackChannelLogoutUri = input.BackChannelLogoutUri;
        proposed.BackChannelLogoutSessionRequired = input.BackChannelLogoutSessionRequired;
    }

    private static void Apply(Client client, ClientAuthenticationInputModel input, AuthenticationLists lists)
    {
        client.RequirePkce = input.RequirePkce;
        client.RequireClientSecret = input.RequireClientSecret;
        ReplaceCollection(client.AllowedGrantTypes, lists.GrantTypes,
            grantType => new ClientGrantType { GrantType = grantType });
        ReplaceCollection(client.RedirectUris, lists.RedirectUris,
            uri => new ClientRedirectUri { RedirectUri = uri });
        ReplaceCollection(client.PostLogoutRedirectUris, lists.PostLogoutUris,
            uri => new ClientPostLogoutRedirectUri { PostLogoutRedirectUri = uri });
        ReplaceCollection(client.AllowedCorsOrigins, lists.CorsOrigins,
            origin => new ClientCorsOrigin { Origin = origin });
        client.FrontChannelLogoutUri = input.FrontChannelLogoutUri;
        client.FrontChannelLogoutSessionRequired = input.FrontChannelLogoutSessionRequired;
        client.BackChannelLogoutUri = input.BackChannelLogoutUri;
        client.BackChannelLogoutSessionRequired = input.BackChannelLogoutSessionRequired;
    }

    private async Task<AdminMutationResult> DenyAuthenticationValidationFailureAsync(
        string clientId, ValidationErrorDictionary errors, CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.UpdateAuthentication, AuditReasonCode.ValidationFailed, clientId, clientId,
            "Client authentication validation failed.", cancellationToken);
        return AdminMutationResult.ValidationFailure(errors);
    }

    private async Task<AdminMutationResult> DenyAuthenticationFailedAsync(
        string clientId, string targetName, AdminMutationResult outcome, CancellationToken cancellationToken)
    {
        AuditReasonCode reason = outcome.Status == AdminMutationStatus.NotFound
            ? AuditReasonCode.NotFound
            : AuditReasonCode.ValidationFailed;
        await audit.DeniedAsync(AuditAction.UpdateAuthentication, reason, clientId, targetName,
            outcome.ErrorMessage ?? "Client authentication validation failed.", cancellationToken);
        return outcome;
    }
}
