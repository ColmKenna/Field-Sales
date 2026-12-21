using System.Data;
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

public sealed class ClientAuthenticationService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator)
    : IClientAuthenticationService
{
    private const string GrantTypeAuthorizationCode = Duende.IdentityModel.OidcConstants.GrantTypes.AuthorizationCode;
    private const string GrantTypeClientCredentials = Duende.IdentityModel.OidcConstants.GrantTypes.ClientCredentials;

    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.Client);
    private readonly IClientConfigurationValidator clientConfigurationValidator = clientConfigurationValidator;
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;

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
        audit.RunAsync(
            AuditAction.UpdateAuthentication,
            clientId.Value,
            clientId.Value,
            operation => UpdateClientAuthenticationCoreAsync(clientId.Value, input, operation, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientAuthenticationCoreAsync(string clientId,
        ClientAuthenticationInputModel input, AuditOperation operation, CancellationToken cancellationToken)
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
            return await ClientEntityHelper.DenyValidationAsync(audit, AuditAction.UpdateAuthentication, clientId,
                clientId, "Client authentication validation failed.", errors, cancellationToken);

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

                Duende.IdentityServer.Models.Client proposed = client.ToModel();
                Propose(proposed, input, lists);
                string? validationError = await ClientEntityHelper.ValidateClientAsync(
                    clientConfigurationValidator, proposed, cancellationToken);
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
            return await ClientEntityHelper.DenyMutationOutcomeAsync(audit, AuditAction.UpdateAuthentication, clientId,
                targetName, "Client authentication validation failed.", outcome, cancellationToken);

        await audit.SucceededAsync(AuditAction.UpdateAuthentication, clientId, targetName,
            "Updated authentication settings", cancellationToken);
        return outcome;
    }

    private static (bool HasDrifted, string? DriftDetails) EvaluatePresetDrift(Client entity,
        List<string> currentGrantTypes)
    {
        string? preset = entity.Properties.FirstOrDefault(p => p.Key == ClientCreateService.PresetPropertyKey)?.Value;
        if (string.IsNullOrWhiteSpace(preset))
            return (false, null);

        (bool expectedPkce, bool expectedSecret, string[] expectedGrantTypes) = preset switch
        {
            "m2m" => (false, true, new[] { GrantTypeClientCredentials }),
            "spa-nobff" => (true, false, new[] { GrantTypeAuthorizationCode }),
            _ => (true, true, new[] { GrantTypeAuthorizationCode })
        };

        var mismatches = new List<string>();
        if (entity.RequirePkce != expectedPkce)
            mismatches.Add(
                $"PKCE is {(entity.RequirePkce ? "required" : "optional")}, preset '{preset}' expects {(expectedPkce ? "required" : "optional")}");

        if (entity.RequireClientSecret != expectedSecret)
            mismatches.Add(
                $"Client secret is {(entity.RequireClientSecret ? "required" : "not required")}, preset '{preset}' expects {(expectedSecret ? "required" : "not required")}");

        var expectedSorted = expectedGrantTypes.OrderBy(g => g, StringComparer.Ordinal).ToList();
        if (!currentGrantTypes.SequenceEqual(expectedSorted, StringComparer.Ordinal))
            mismatches.Add(
                $"Grant types are [{string.Join(", ", currentGrantTypes)}], preset '{preset}' expects [{string.Join(", ", expectedSorted)}]");

        return mismatches.Count > 0 ? (true, string.Join("; ", mismatches)) : (false, null);
    }

    /// <summary>Tidies the entered lists and records every rule the input breaks.</summary>
    private static AuthenticationLists ReadAuthenticationLists(ClientAuthenticationInputModel input,
        ValidationErrorDictionary errors)
    {
        List<string> grantTypes = ReadGrantTypes(input.GrantTypes, errors);
        List<string> redirectUris = ReadHttpUris(input.RedirectUris, ValidationConstants.MaxClientRedirectUriLength,
            "Input.RedirectUris",
            "Each Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.", errors);
        List<string> postLogoutUris = ReadHttpUris(input.PostLogoutRedirectUris,
            ValidationConstants.MaxClientPostLogoutRedirectUriLength, "Input.PostLogoutRedirectUris",
            "Each Post-Logout Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit.",
            errors);
        List<string> corsOrigins = ReadCorsOrigins(input.CorsOrigins, errors);

        ValidateOptionalLogoutUri(input.FrontChannelLogoutUri, "Input.FrontChannelLogoutUri",
            "Front-channel logout URI must be an absolute HTTP or HTTPS URL within the configured length limit.",
            errors);
        ValidateOptionalLogoutUri(input.BackChannelLogoutUri, "Input.BackChannelLogoutUri",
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
        ClientEntityHelper.ReplaceCollection(client.AllowedGrantTypes, lists.GrantTypes,
            grantType => new ClientGrantType { GrantType = grantType });
        ClientEntityHelper.ReplaceCollection(client.RedirectUris, lists.RedirectUris,
            uri => new ClientRedirectUri { RedirectUri = uri });
        ClientEntityHelper.ReplaceCollection(client.PostLogoutRedirectUris, lists.PostLogoutUris,
            uri => new ClientPostLogoutRedirectUri { PostLogoutRedirectUri = uri });
        ClientEntityHelper.ReplaceCollection(client.AllowedCorsOrigins, lists.CorsOrigins,
            origin => new ClientCorsOrigin { Origin = origin });
        client.FrontChannelLogoutUri = input.FrontChannelLogoutUri;
        client.FrontChannelLogoutSessionRequired = input.FrontChannelLogoutSessionRequired;
        client.BackChannelLogoutUri = input.BackChannelLogoutUri;
        client.BackChannelLogoutSessionRequired = input.BackChannelLogoutSessionRequired;
    }

    /// <summary>The lists an admin entered, trimmed and de-duplicated.</summary>
    private sealed record AuthenticationLists(List<string> GrantTypes, List<string> RedirectUris,
        List<string> PostLogoutUris, List<string> CorsOrigins);
}
