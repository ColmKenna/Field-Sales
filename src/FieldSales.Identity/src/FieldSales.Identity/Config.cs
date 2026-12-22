using FieldSales.Snapshot.Contracts;
using FieldSales.StaffAccess;
using Duende.IdentityServer;
using Duende.IdentityServer.Models;
using FieldSales.Identity.Services.Users;
using FieldSales.Identity.Services.Validation;

namespace FieldSales.Identity;

/// <summary>
///     A seeded client's identity, display name, redirect origin, and shared secret, kept together
///     instead of traveling as four separate parameters from <c>Program.cs</c> through
///     <see cref="Data.SeedData" /> to <see cref="Config.Clients" />.
/// </summary>
public sealed record SeedClientSpec(string ClientId, string ClientName, AbsoluteHttpUri Uri, string Secret);

/// <summary>
///     Token lifetimes applied to the seeded staff client. Duende's own <see cref="Client" />
///     defaults these exact values (3600/300/300) when a Client sets none of them, so this record
///     changes nothing on its own — it exists so <c>IdentityServer:TokenLifetimes</c> in
///     configuration is a real, exercised knob rather than a value nothing reads.
/// </summary>
public sealed record TokenLifetimes(
    int AccessTokenLifetimeSeconds,
    int IdentityTokenLifetimeSeconds,
    int AuthorizationCodeLifetimeSeconds)
{
    public static TokenLifetimes Default { get; } = new(
        AccessTokenLifetimeSeconds: 3600,
        IdentityTokenLifetimeSeconds: 300,
        AuthorizationCodeLifetimeSeconds: 300);

    public static TokenLifetimes FromConfiguration(IConfiguration configuration) => new(
        configuration.GetValue(
            "IdentityServer:TokenLifetimes:AccessTokenLifetimeSeconds",
            Default.AccessTokenLifetimeSeconds),
        configuration.GetValue(
            "IdentityServer:TokenLifetimes:IdentityTokenLifetimeSeconds",
            Default.IdentityTokenLifetimeSeconds),
        configuration.GetValue(
            "IdentityServer:TokenLifetimes:AuthorizationCodeLifetimeSeconds",
            Default.AuthorizationCodeLifetimeSeconds));
}

public static class Config
{
    public const string StaffWebClientId = StaffApiContract.WebClientId;
    public const string ApiScopeName = StaffApiContract.Scope;
    public const string ApiResourceName = StaffApiContract.Audience;

    // Owned by the extracted admin-services library (ProtectedAdminRoles) so the host and the
    // library's self-demotion/last-administrator guards can never drift onto different role names.
    public const string SysAdminRole = ProtectedAdminRoles.SysAdmin;

    private static readonly string[] RoleClaimTypes = ["role"];

    public static IEnumerable<IdentityResource> IdentityResources =>
        new[]
        {
            new IdentityResources.OpenId(),
            new IdentityResources.Profile(),
            new IdentityResources.Email(),
            new IdentityResource(
                "roles",
                "Roles",
                RoleClaimTypes)
        };

    public static IEnumerable<ApiScope> ApiScopes =>
        new[]
        {
            new ApiScope(ApiScopeName, "Field Sales API")
        };

    public static IEnumerable<ApiResource> ApiResources =>
        new[]
        {
            new ApiResource(ApiResourceName, "Field Sales API")
            {
                Scopes = { ApiScopeName },
                UserClaims = { "role" }
            }
        };

    /// <summary>
    ///     The tablet app (WI-032, P7): a public native client signing in through the system browser with PKCE.
    ///     Its one-time refresh token expires 24 hours after sign-in, so online sign-in matches the tablet's
    ///     24-hour offline window; access, identity and code lifetimes follow configuration like the website's.
    /// </summary>
    public static Client TabletClient(TokenLifetimes tokenLifetimes) => new()
    {
        ClientId = TabletClientContract.ClientId,
        ClientName = TabletClientContract.ClientName,
        AllowedGrantTypes = GrantTypes.Code,
        RequirePkce = true,
        RequireClientSecret = false,
        RedirectUris = { TabletClientContract.RedirectUri },
        PostLogoutRedirectUris = { TabletClientContract.PostLogoutRedirectUri },
        AllowedScopes =
        {
            IdentityServerConstants.StandardScopes.OpenId,
            IdentityServerConstants.StandardScopes.Profile,
            "roles",
            ApiScopeName
        },
        AllowOfflineAccess = true,
        RefreshTokenUsage = TokenUsage.OneTimeOnly,
        RefreshTokenExpiration = TokenExpiration.Absolute,
        AbsoluteRefreshTokenLifetime = (int)TabletClientContract.SignInLifetime.TotalSeconds,
        RequireConsent = false,
        AccessTokenLifetime = tokenLifetimes.AccessTokenLifetimeSeconds,
        IdentityTokenLifetime = tokenLifetimes.IdentityTokenLifetimeSeconds,
        AuthorizationCodeLifetime = tokenLifetimes.AuthorizationCodeLifetimeSeconds
    };

    public static IEnumerable<Client> Clients(IReadOnlyList<SeedClientSpec> clients, TokenLifetimes tokenLifetimes) =>
        clients.Select(spec => new Client
        {
            ClientId = spec.ClientId,
            ClientName = spec.ClientName,
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = true,
            RequireClientSecret = true,
            ClientSecrets = { new Secret(spec.Secret.Sha256()) },
            RedirectUris = { $"{spec.Uri}/signin-oidc" },
            PostLogoutRedirectUris = { $"{spec.Uri}/signout-callback-oidc" },
            FrontChannelLogoutUri = $"{spec.Uri}/signout-oidc",
            AllowedScopes =
            {
                IdentityServerConstants.StandardScopes.OpenId,
                IdentityServerConstants.StandardScopes.Profile,
                "roles",
                ApiScopeName
            },
            AllowOfflineAccess = true,
            RequireConsent = false,
            AccessTokenLifetime = tokenLifetimes.AccessTokenLifetimeSeconds,
            IdentityTokenLifetime = tokenLifetimes.IdentityTokenLifetimeSeconds,
            AuthorizationCodeLifetime = tokenLifetimes.AuthorizationCodeLifetimeSeconds
        });
}
