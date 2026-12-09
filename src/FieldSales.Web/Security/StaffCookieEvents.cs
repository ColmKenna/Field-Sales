using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FieldSales.StaffAccess;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace FieldSales.Web.Security;

public sealed class StaffCookieEvents(
    IHttpClientFactory clients,
    IConfiguration configuration,
    TimeProvider timeProvider,
    IStaffRoleLookup roleLookup,
    StaffAreaService areas,
    AccessChangedTokenService accessChangedTokens,
    ILogger<StaffCookieEvents> logger) : CookieAuthenticationEvents
{
    public const string LookupUnavailableKey = StaffApiContract.LookupUnavailableKey;
    public const string RemovedRoleClaimType = "fieldsales:removed-staff-role";

    /// <summary>The named client for the token endpoint. It never retries: a refresh token is single use, so a replayed
    /// request would be refused and sign the user out.</summary>
    public const string TokenClientName = "StaffTokenRefresh";

    private enum RefreshOutcome { Refreshed, Rejected, Unavailable }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        // Sign-out remains available when the identity host cannot answer role lookups.
        if (context.Request.Path == "/SignOut") return;

        string? expiryText = context.Properties.GetTokenValue("expires_at");
        if (!DateTimeOffset.TryParse(expiryText, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out DateTimeOffset expiry)
            || expiry <= timeProvider.GetUtcNow().AddMinutes(1))
        {
            switch (await RefreshTokenAsync(context))
            {
                case RefreshOutcome.Rejected:
                    await RejectAsync(context);
                    return;
                case RefreshOutcome.Unavailable:
                    MarkUnavailable(context);
                    return;
            }
        }

        string? token = context.Properties.GetTokenValue("access_token");
        string? subject = context.Principal.GetStaffSubject();
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(subject))
        {
            await RejectAsync(context);
            return;
        }

        StaffRoleLookupResult result;
        try
        {
            result = await roleLookup.GetRolesAsync(token, subject, context.HttpContext.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Current staff roles could not be checked.");
            MarkUnavailable(context);
            return;
        }
        if (!result.TokenAccepted)
        {
            await RejectAsync(context);
            return;
        }

        StaffRoleReplacement replacement = StaffRoleClaims.ReplaceBusinessRoles(context.Principal!, result.Roles);
        if (replacement.Changed)
        {
            ClaimsIdentity identity = context.Principal!.Identities.First();
            foreach (Claim claim in identity.FindAll(RemovedRoleClaimType)
                         .Where(claim => result.Roles.Contains(claim.Value, StringComparer.Ordinal)).ToArray())
                identity.RemoveClaim(claim);
            foreach (string role in replacement.RemovedRoles)
                if (!context.Principal.HasClaim(RemovedRoleClaimType, role))
                    identity.AddClaim(new Claim(RemovedRoleClaimType, role));
            context.ReplacePrincipal(context.Principal!);
            context.ShouldRenew = true;
            await areas.ClearUnpermittedAreaAsync(context.Principal!, context.HttpContext.RequestAborted);
        }
    }

    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    {
        StaffArea? area = StaffAreas.ForLocalUrl(context.Request.Path.ToString());
        string? subject = context.HttpContext.User.GetStaffSubject();
        if (area is null || string.IsNullOrWhiteSpace(subject)
            || !context.HttpContext.User.HasClaim(RemovedRoleClaimType, area.Role))
            return base.RedirectToAccessDenied(context);

        bool wasWrite = !HttpMethods.IsGet(context.Request.Method)
                        && !HttpMethods.IsHead(context.Request.Method);
        string state = accessChangedTokens.Create(subject, area.Key, wasWrite);
        context.Response.Redirect($"/AccessChanged?state={Uri.EscapeDataString(state)}");
        return Task.CompletedTask;
    }

    /// <summary>Renews the API access token. The identity host refusing the refresh token signs the user out; the host
    /// failing or not answering in time keeps the session and answers 503, as an unavailable role lookup does.</summary>
    private async Task<RefreshOutcome> RefreshTokenAsync(CookieValidatePrincipalContext context)
    {
        string? refreshToken = context.Properties.GetTokenValue("refresh_token");
        if (string.IsNullOrWhiteSpace(refreshToken)) return RefreshOutcome.Rejected;

        string authority = configuration["Authentication:Authority"]
            ?? throw new InvalidOperationException("Authentication:Authority is required.");
        string secret = configuration["Authentication:ClientSecret"]
            ?? throw new InvalidOperationException("Authentication:ClientSecret is required.");
        CancellationToken cancellationToken = context.HttpContext.RequestAborted;
        HttpClient client = clients.CreateClient(TokenClientName);
        try
        {
            using HttpResponseMessage response = await client.PostAsync(
                $"{authority.TrimEnd('/')}/connect/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = StaffApiContract.WebClientId,
                    ["client_secret"] = secret,
                    ["refresh_token"] = refreshToken
                }), cancellationToken);

            // 400 is invalid_grant (expired, revoked or already used); 401 is invalid_client.
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized) return RefreshOutcome.Rejected;
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("The staff access token could not be refreshed: the identity host answered {Status}.",
                    (int)response.StatusCode);
                return RefreshOutcome.Unavailable;
            }

            using JsonDocument json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (!json.RootElement.TryGetProperty("access_token", out JsonElement accessToken)
                || accessToken.ValueKind != JsonValueKind.String
                || !json.RootElement.TryGetProperty("expires_in", out JsonElement expiresIn)
                || !expiresIn.TryGetInt32(out int seconds)
                || seconds <= 0)
            {
                logger.LogWarning("The staff access token could not be refreshed: the identity host's reply was incomplete.");
                return RefreshOutcome.Unavailable;
            }

            context.Properties.UpdateTokenValue("access_token", accessToken.GetString()!);
            context.Properties.UpdateTokenValue("expires_at", timeProvider.GetUtcNow().AddSeconds(seconds).ToString("o"));
            if (json.RootElement.TryGetProperty("refresh_token", out JsonElement newRefreshToken)
                && newRefreshToken.ValueKind == JsonValueKind.String)
                context.Properties.UpdateTokenValue("refresh_token", newRefreshToken.GetString()!);
            context.ShouldRenew = true; // Cookie middleware renews this key in the server-side store.
            return RefreshOutcome.Refreshed;
        }
        catch (Exception exception) when (StaffApiTransport.IsOutage(exception, cancellationToken) || exception is JsonException)
        {
            logger.LogWarning(exception, "The staff access token could not be refreshed.");
            return RefreshOutcome.Unavailable;
        }
    }

    /// <summary>Answers this request with 503 (see Program) without signing the user out.</summary>
    private static void MarkUnavailable(CookieValidatePrincipalContext context)
    {
        context.HttpContext.Items[LookupUnavailableKey] = true;
        context.RejectPrincipal();
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
