using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Secrets;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed partial class ClientCreateService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator,
    TimeProvider? timeProvider = null) : IClientCreateService
{
    private readonly TimeProvider timeProvider = timeProvider ?? TimeProvider.System;
    public const string PresetPropertyKey = "admin:preset";
    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.Client);
    private readonly IClientConfigurationValidator clientConfigurationValidator = clientConfigurationValidator;

    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;

    public async Task<List<string>> GetAvailableScopesAsync(CancellationToken cancellationToken = default)
    {
        List<string> identityScopes = await configurationDbContext.IdentityResources
            .AsNoTracking()
            .Select(i => i.Name)
            .ToListAsync(cancellationToken);

        List<string> apiScopes = await configurationDbContext.ApiScopes
            .AsNoTracking()
            .Select(a => a.Name)
            .ToListAsync(cancellationToken);

        var availableScopes = identityScopes
            .Concat(apiScopes)
            .Distinct()
            .OrderBy(s => s)
            .ToList();

        return availableScopes;
    }

    public Task<ClientCreateResult> CreateClientAsync(ClientCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        string targetId = input?.ClientId?.Trim() ?? string.Empty;
        string targetName = input?.ClientName?.Trim() ?? targetId;
        return this.audit.RunAsync(
            AuditAction.Create,
            targetId,
            targetName,
            audit => CreateClientCoreAsync(input!, audit, cancellationToken),
            cancellationToken);
    }

    public Task<ClientCreateResult> CloneClientAsync(string sourceClientId, ClientCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        string targetId = input?.ClientId?.Trim() ?? string.Empty;
        string targetName = input?.ClientName?.Trim() ?? targetId;
        return this.audit.RunAsync(
            AuditAction.Create,
            targetId,
            targetName,
            audit => CloneClientCoreAsync(sourceClientId, input!, audit, cancellationToken),
            cancellationToken);
    }

    private async Task<ClientCreateResult> CloneClientCoreAsync(string sourceClientId, ClientCreateInputModel input,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        Client? sourceClient = await configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.RedirectUris)
            .Include(c => c.PostLogoutRedirectUris)
            .Include(c => c.AllowedCorsOrigins)
            .Include(c => c.AllowedScopes)
            .Include(c => c.Properties)
            .FirstOrDefaultAsync(c => c.ClientId == sourceClientId, cancellationToken);

        if (sourceClient is null)
            return await this.audit.DeniedAsync(AuditAction.Create, AuditReasonCode.NotFound,
                input.ClientId ?? string.Empty, input.ClientName ?? string.Empty,
                $"Source client '{sourceClientId}' was not found.",
                ClientCreateResult.Failed("Source client not found."), cancellationToken);

        string? clientId = input.ClientId?.Trim();
        string? clientName = input.ClientName?.Trim();
        string? description = input.Description?.Trim();

        bool clientIdIsInUse = await configurationDbContext.Clients
            .AsNoTracking()
            .AnyAsync(c => c.ClientId == clientId, cancellationToken);

        if (clientIdIsInUse)
            return await this.audit.DeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision,
                clientId!, clientName!, $"A client with ID '{clientId}' already exists.",
                ClientCreateResult.Failed("ClientId", $"A client with ID '{clientId}' already exists.",
                    AdminMutationStatus.Conflict), cancellationToken);

        Client clonedClient = CopyOf(sourceClient, clientId!, clientName!, description);

        string? plaintextSecret = null;
        if (clonedClient.RequireClientSecret)
        {
            GeneratedClientSecret generated = ClientSecretFactory.Create(timeProvider, "Initial client secret (cloned)");
            plaintextSecret = generated.Plaintext;
            clonedClient.ClientSecrets.Add(generated.Secret);
        }

        audit.TargetName = clientName ?? clientId ?? string.Empty;
        return await PersistClientAsync(clonedClient, plaintextSecret, $"Cloned client '{clientName}' from '{sourceClientId}'", cancellationToken);
    }

    /// <summary>A new client with the source's settings, grant types, URIs, scopes and properties, and no secrets.</summary>
    private static Client CopyOf(Client sourceClient, string clientId, string clientName, string? description) => new()
    {
        ClientId = clientId,
        ClientName = clientName,
        Description = description,
        Enabled = sourceClient.Enabled,
        ProtocolType = sourceClient.ProtocolType,
        RequireClientSecret = sourceClient.RequireClientSecret,
        RequireConsent = sourceClient.RequireConsent,
        AllowRememberConsent = sourceClient.AllowRememberConsent,
        AlwaysIncludeUserClaimsInIdToken = sourceClient.AlwaysIncludeUserClaimsInIdToken,
        RequirePkce = sourceClient.RequirePkce,
        AllowPlainTextPkce = sourceClient.AllowPlainTextPkce,
        RequireRequestObject = sourceClient.RequireRequestObject,
        AllowAccessTokensViaBrowser = sourceClient.AllowAccessTokensViaBrowser,
        FrontChannelLogoutUri = sourceClient.FrontChannelLogoutUri,
        FrontChannelLogoutSessionRequired = sourceClient.FrontChannelLogoutSessionRequired,
        BackChannelLogoutUri = sourceClient.BackChannelLogoutUri,
        BackChannelLogoutSessionRequired = sourceClient.BackChannelLogoutSessionRequired,
        AllowOfflineAccess = sourceClient.AllowOfflineAccess,
        IdentityTokenLifetime = sourceClient.IdentityTokenLifetime,
        AllowedIdentityTokenSigningAlgorithms = sourceClient.AllowedIdentityTokenSigningAlgorithms,
        AccessTokenLifetime = sourceClient.AccessTokenLifetime,
        AuthorizationCodeLifetime = sourceClient.AuthorizationCodeLifetime,
        ConsentLifetime = sourceClient.ConsentLifetime,
        AbsoluteRefreshTokenLifetime = sourceClient.AbsoluteRefreshTokenLifetime,
        SlidingRefreshTokenLifetime = sourceClient.SlidingRefreshTokenLifetime,
        RefreshTokenUsage = sourceClient.RefreshTokenUsage,
        UpdateAccessTokenClaimsOnRefresh = sourceClient.UpdateAccessTokenClaimsOnRefresh,
        RefreshTokenExpiration = sourceClient.RefreshTokenExpiration,
        AccessTokenType = sourceClient.AccessTokenType,
        EnableLocalLogin = sourceClient.EnableLocalLogin,
        IncludeJwtId = sourceClient.IncludeJwtId,
        AlwaysSendClientClaims = sourceClient.AlwaysSendClientClaims,
        ClientClaimsPrefix = sourceClient.ClientClaimsPrefix,
        PairWiseSubjectSalt = sourceClient.PairWiseSubjectSalt,
        UserSsoLifetime = sourceClient.UserSsoLifetime,
        UserCodeType = sourceClient.UserCodeType,
        DeviceCodeLifetime = sourceClient.DeviceCodeLifetime,
        CibaLifetime = sourceClient.CibaLifetime,
        PollingInterval = sourceClient.PollingInterval,
        CoordinateLifetimeWithUserSession = sourceClient.CoordinateLifetimeWithUserSession,

        AllowedGrantTypes = sourceClient.AllowedGrantTypes
            .Select(g => new ClientGrantType { GrantType = g.GrantType }).ToList(),
        RedirectUris = sourceClient.RedirectUris.Select(u => new ClientRedirectUri { RedirectUri = u.RedirectUri })
            .ToList(),
        PostLogoutRedirectUris = sourceClient.PostLogoutRedirectUris.Select(u => new ClientPostLogoutRedirectUri
        { PostLogoutRedirectUri = u.PostLogoutRedirectUri }).ToList(),
        AllowedCorsOrigins = sourceClient.AllowedCorsOrigins.Select(c => new ClientCorsOrigin { Origin = c.Origin })
            .ToList(),
        AllowedScopes = sourceClient.AllowedScopes.Select(s => new ClientScope { Scope = s.Scope }).ToList(),
        Properties = sourceClient.Properties.Select(p => new ClientProperty { Key = p.Key, Value = p.Value })
            .ToList(),
        ClientSecrets = []
    };

    private async Task<ClientCreateResult> CreateClientCoreAsync(ClientCreateInputModel input,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var errors = new ValidationErrorDictionary();
        ClientDraft draft = ReadDraft(input, errors);
        string? clientId = draft.ClientId;
        string? clientName = draft.ClientName;
        List<string> scopes = draft.Scopes;

        // Validate scopes against the durable resource sets. Never invent fallback scopes:
        // a name absent from both stores must be rejected rather than becoming active later.
        var validSystemScopes =
            new HashSet<string>(await GetAvailableScopesAsync(cancellationToken), StringComparer.Ordinal);
        ValidateScopes(scopes, validSystemScopes, errors);

        if (errors.HasErrors)
            return await this.audit.DeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed,
                clientId ?? string.Empty, clientName ?? string.Empty, "Client creation validation failed.",
                ClientCreateResult.Failed(errors), cancellationToken);

        bool clientIdIsInUse = await configurationDbContext.Clients
            .AsNoTracking()
            .AnyAsync(c => c.ClientId == clientId, cancellationToken);

        if (clientIdIsInUse)
            return await this.audit.DeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision,
                clientId!, clientName!, $"A client with ID '{clientId}' already exists.",
                ClientCreateResult.Failed("ClientId", $"A client with ID '{clientId}' already exists.",
                    AdminMutationStatus.Conflict), cancellationToken);

        Client client = NewClient(input, draft);

        if (scopes.Count == 0 && input.SelectedPreset != ClientPresetIds.MachineToMachine)
        {
            if (!validSystemScopes.Contains("openid"))
                return await this.audit.DeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed,
                    clientId!, clientName!, "Client creation requires the 'openid' identity resource.",
                    ClientCreateResult.Failed("AllowedScopes",
                        "The required 'openid' identity resource is not configured."), cancellationToken);

            scopes.Add("openid");
            if (validSystemScopes.Contains("profile")) scopes.Add("profile");
        }

        foreach (string scope in scopes) client.AllowedScopes.Add(new ClientScope { Scope = scope });

        string? plaintextSecret = null;
        if (input.RequireClientSecret)
        {
            GeneratedClientSecret generated = ClientSecretFactory.Create(timeProvider, "Initial client secret");
            plaintextSecret = generated.Plaintext;
            client.ClientSecrets.Add(generated.Secret);
        }

        audit.TargetName = clientName ?? clientId ?? string.Empty;
        return await PersistClientAsync(client, plaintextSecret, $"Created client '{clientName}'", cancellationToken);
    }

    /// <summary>What the admin entered, trimmed and de-duplicated.</summary>
    private sealed record ClientDraft(string? ClientId, string? ClientName, string? Description, List<string> RedirectUris,
        List<string> PostLogoutUris, List<string> CorsOrigins, List<string> GrantTypes, List<string> Scopes);

    /// <summary>Tidies the input and records every rule it breaks, except whether its scopes exist.</summary>
    private static ClientDraft ReadDraft(ClientCreateInputModel input, ValidationErrorDictionary errors)
    {
        string? clientId = input.ClientId?.Trim();
        if (string.IsNullOrWhiteSpace(clientId))
            errors.AddError("ClientId", "Client ID is required.");
        else if (clientId.Length > ValidationConstants.MaxClientIdLength)
            errors.AddError("ClientId", $"Client ID cannot exceed {ValidationConstants.MaxClientIdLength} characters.");

        string? clientName = input.ClientName?.Trim();
        if (string.IsNullOrWhiteSpace(clientName))
            errors.AddError("ClientName", "Client Name is required.");
        else if (clientName.Length > ValidationConstants.MaxNameLength)
            errors.AddError("ClientName", $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters.");

        string? description = input.Description?.Trim();
        if (description is not null && description.Length > ValidationConstants.MaxDescriptionLength)
            errors.AddError("Description",
                $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters.");

        List<string> redirectUris = ClientInputNormalizer.TrimmedDistinct(input.RedirectUris);
        if (ClientInputNormalizer.FirstInvalidHttpOrHttpsUri(redirectUris, ValidationConstants.MaxClientRedirectUriLength) is { } redirectUri)
            errors.AddError("RedirectUris", $"Redirect URI '{redirectUri}' must be an absolute HTTP or HTTPS URL.");

        List<string> postLogoutUris = ClientInputNormalizer.TrimmedDistinct(input.PostLogoutRedirectUris);
        if (ClientInputNormalizer.FirstInvalidHttpOrHttpsUri(postLogoutUris, ValidationConstants.MaxClientPostLogoutRedirectUriLength) is { } postLogoutUri)
            errors.AddError("PostLogoutRedirectUris",
                $"Post-logout redirect URI '{postLogoutUri}' must be an absolute HTTP or HTTPS URL.");

        if (!ClientInputNormalizer.TryNormalizeCorsOrigins(input.CorsOrigins, out List<string> corsOrigins, out string? invalidOrigin))
            errors.AddError("CorsOrigins",
                $"CORS origin '{invalidOrigin}' must contain only an HTTP or HTTPS scheme, host, and optional port.");

        List<string> grantTypes = ClientInputNormalizer.TrimmedDistinct(input.GrantTypes);
        if (grantTypes.Any(grantType => grantType.Length > ValidationConstants.MaxGrantTypeLength))
            errors.AddError("GrantTypes",
                $"Grant types cannot exceed {ValidationConstants.MaxGrantTypeLength} characters.");

        return new(clientId, clientName, description, redirectUris, postLogoutUris, corsOrigins, grantTypes,
            ClientInputNormalizer.TrimmedDistinct(input.AllowedScopes));
    }

    private static void ValidateScopes(List<string> scopes, HashSet<string> validSystemScopes, ValidationErrorDictionary errors)
    {
        if (scopes.Any(scope => scope.Length > ValidationConstants.MaxScopeNameLength))
        {
            errors.AddError("AllowedScopes",
                $"Scopes cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");
            return;
        }

        string? unknownScope = scopes.FirstOrDefault(scope => !validSystemScopes.Contains(scope));
        if (unknownScope is not null)
            errors.AddError("AllowedScopes",
                $"Scope '{unknownScope}' is not a valid API scope or identity resource.");
    }

    /// <summary>The new client with its preset, grant types and URIs. Scopes and the secret are added by the caller.</summary>
    private static Client NewClient(ClientCreateInputModel input, ClientDraft draft)
    {
        var client = new Client
        {
            ClientId = draft.ClientId!,
            ClientName = draft.ClientName!,
            Description = draft.Description,
            Enabled = true,
            RequirePkce = input.RequirePkce,
            RequireClientSecret = input.RequireClientSecret,
            AccessTokenLifetime = 3600,
            IdentityTokenLifetime = 300,
            AllowedGrantTypes = [],
            RedirectUris = [],
            PostLogoutRedirectUris = [],
            AllowedCorsOrigins = [],
            AllowedScopes = [],
            ClientSecrets = [],
            Properties = []
        };

        if (!string.IsNullOrWhiteSpace(input.SelectedPreset))
            client.Properties.Add(new ClientProperty
            {
                Key = PresetPropertyKey,
                Value = input.SelectedPreset
            });

        List<string> grantTypes = draft.GrantTypes;
        if (grantTypes.Count == 0)
            grantTypes = input.SelectedPreset == ClientPresetIds.MachineToMachine
                ? [Duende.IdentityModel.OidcConstants.GrantTypes.ClientCredentials]
                : [Duende.IdentityModel.OidcConstants.GrantTypes.AuthorizationCode];

        foreach (string grantType in grantTypes)
            client.AllowedGrantTypes.Add(new ClientGrantType { GrantType = grantType });

        foreach (string uri in draft.RedirectUris) client.RedirectUris.Add(new ClientRedirectUri { RedirectUri = uri });

        foreach (string uri in draft.PostLogoutUris)
            client.PostLogoutRedirectUris.Add(new ClientPostLogoutRedirectUri { PostLogoutRedirectUri = uri });

        foreach (string origin in draft.CorsOrigins) client.AllowedCorsOrigins.Add(new ClientCorsOrigin { Origin = origin });

        return client;
    }

    private async Task<ClientCreateResult> PersistClientAsync(Client client, string? plaintextSecret,
        string details, CancellationToken cancellationToken)
    {
        var validationContext = new ClientConfigurationValidationContext(client.ToModel());
        await clientConfigurationValidator.ValidateAsync(validationContext, cancellationToken);
        if (!validationContext.IsValid)
        {
            string message = validationContext.ErrorMessage ?? "Invalid client configuration.";
            return await audit.DeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed,
                client.ClientId, client.ClientName, message, ClientCreateResult.Failed(message), cancellationToken);
        }
        try
        {
            configurationDbContext.Clients.Add(client);
            await configurationDbContext.SaveChangesAsync(cancellationToken);
            await audit.SucceededAsync(AuditAction.Create, client.ClientId, client.ClientName, details, cancellationToken);
            return ClientCreateResult.Succeeded(client.ClientId, plaintextSecret);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            return await audit.DeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision,
                client.ClientId, client.ClientName, $"A client with ID '{client.ClientId}' already exists.",
                ClientCreateResult.Failed("ClientId", $"A client with ID '{client.ClientId}' already exists.",
                    AdminMutationStatus.Conflict), cancellationToken);
        }
    }
}
