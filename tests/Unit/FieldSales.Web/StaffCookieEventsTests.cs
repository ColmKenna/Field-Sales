using System.Net;
using System.Security.Claims;
using System.Text;
using FieldSales.StaffAccess;
using FieldSales.Web.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class StaffCookieEventsTests : IDisposable
{
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly List<IDisposable> owned = [];

    public void Dispose() => owned.ForEach(item => item.Dispose());

    [Fact]
    public async Task ExpiringApiTokenIsRefreshedInsideServerSession()
    {
        string? posted = null;
        using HttpClient client = new(new ReplyHandler(async request =>
        {
            Assert.Equal("https://localhost:7201/connect/token", request.RequestUri?.ToString());
            posted = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"access_token\":\"new-access\",\"refresh_token\":\"new-refresh\",\"expires_in\":3600}")
            };
        }));
        RecordingRoleLookup lookup = new();
        ServiceCollection services = new();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        using ServiceProvider serviceProvider = services.BuildServiceProvider();
        StaffCookieEvents events = new(new OneClientFactory(client), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Authority"] = "https://localhost:7201",
                ["Authentication:ClientSecret"] = "server-secret"
            }).Build(), Clock, lookup,
            new StaffAreaService(serviceProvider, Clock),
            new AccessChangedTokenService(
                serviceProvider.GetRequiredService<IDataProtectionProvider>(), Clock),
            NullLogger<StaffCookieEvents>.Instance);
        AuthenticationProperties properties = new();
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = "old-access" },
            new AuthenticationToken { Name = "refresh_token", Value = "old-refresh" },
            new AuthenticationToken { Name = "expires_at", Value = Clock.GetUtcNow().AddSeconds(-1).ToString("o") }
        ]);
        AuthenticationTicket ticket = new(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "staff-1")], "Cookies")),
            properties, CookieAuthenticationDefaults.AuthenticationScheme);
        CookieValidatePrincipalContext context = new(new DefaultHttpContext(),
            new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null,
                typeof(CookieAuthenticationHandler)), new CookieAuthenticationOptions(), ticket);

        await events.ValidatePrincipal(context);

        Assert.True(context.ShouldRenew);
        Assert.Equal("new-access", context.Properties.GetTokenValue("access_token"));
        Assert.Equal("new-refresh", context.Properties.GetTokenValue("refresh_token"));
        Assert.Equal(Clock.GetUtcNow().AddSeconds(3600).ToString("o"), context.Properties.GetTokenValue("expires_at"));
        Assert.Contains("grant_type=refresh_token", posted);
        Assert.Contains("refresh_token=old-refresh", posted);
        Assert.Contains("client_secret=server-secret", posted);
        Assert.Equal("new-access", lookup.AccessToken);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Should_SignOut_When_IdentityHostRefusesTheRefreshToken(HttpStatusCode status)
    {
        var (events, context, signOuts, _) = Arrange((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent("{\"error\":\"invalid_grant\"}")
        }));

        await events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        Assert.Equal(1, signOuts.Count);
        Assert.False(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
    }

    [Theory]
    [InlineData("Authentication:Authority")]
    [InlineData("Authentication:ClientSecret")]
    public async Task Should_IdentifyMissingConfigurationBeforePosting_When_RefreshIsRequired(string key)
    {
        var (events, context, signOuts, _) = Arrange((_, _) => throw new InvalidOperationException("Unexpected token request."),
            missingSetting: key);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => events.ValidatePrincipal(context));

        Assert.Equal($"{key} is required.", error.Message);
        Assert.Equal(0, signOuts.Count);
    }

    [Theory]
    [InlineData("""{"access_token":false,"expires_in":3600}""")]
    [InlineData("""{"access_token":"new"}""")]
    [InlineData("""{"access_token":"new","expires_in":0.5}""")]
    [InlineData("""{"access_token":"new","expires_in":0}""")]
    public async Task Should_LeaveStoredTokensIntact_When_TheRefreshReplyIsIncomplete(string body)
    {
        var (events, context, signOuts, _) = Arrange((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }));
        string? expiry = context.Properties.GetTokenValue("expires_at");

        await events.ValidatePrincipal(context);

        Assert.True(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
        Assert.Equal(0, signOuts.Count);
        Assert.Equal("old-access", context.Properties.GetTokenValue("access_token"));
        Assert.Equal("old-refresh", context.Properties.GetTokenValue("refresh_token"));
        Assert.Equal(expiry, context.Properties.GetTokenValue("expires_at"));
    }

    [Theory]
    [InlineData("""{"access_token":"new","expires_in":120}""")]
    [InlineData("""{"access_token":"new","expires_in":120,"refresh_token":null}""")]
    public async Task Should_KeepTheExistingRefreshToken_When_NoReplacementIsIssued(string body)
    {
        var (events, context, signOuts, _) = Arrange((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }));

        await events.ValidatePrincipal(context);

        Assert.True(context.ShouldRenew);
        Assert.Equal(0, signOuts.Count);
        Assert.Equal("new", context.Properties.GetTokenValue("access_token"));
        Assert.Equal("old-refresh", context.Properties.GetTokenValue("refresh_token"));
        Assert.Equal(Clock.GetUtcNow().AddSeconds(120).ToString("o"), context.Properties.GetTokenValue("expires_at"));
    }

    public static TheoryData<string> Outages => new() { "503", "500", "429", "network", "timeout", "bad-json", "no-token" };

    [Theory]
    [MemberData(nameof(Outages))]
    public async Task Should_KeepSessionAndAnswerUnavailable_When_IdentityHostCannotRefresh(string outage)
    {
        var (events, context, signOuts, _) = Arrange((_, _) => outage switch
        {
            "network" => throw new HttpRequestException("refused"),
            "timeout" => throw new TaskCanceledException("timed out", new TimeoutException()),
            "bad-json" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{bad") }),
            "no-token" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"expires_in\":3600}") }),
            _ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)int.Parse(outage)))
        });

        await events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        Assert.Equal(0, signOuts.Count);
        Assert.True(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
        Assert.Equal("old-access", context.Properties.GetTokenValue("access_token"));
        Assert.Equal("old-refresh", context.Properties.GetTokenValue("refresh_token"));
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_CallerCancelsDuringRefresh()
    {
        using CancellationTokenSource aborted = new();
        var (events, context, signOuts, _) = Arrange((_, token) =>
        {
            aborted.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        context.HttpContext.RequestAborted = aborted.Token;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => events.ValidatePrincipal(context));

        Assert.Equal(0, signOuts.Count);
        Assert.False(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
    }

    [Fact]
    public async Task Should_SkipValidation_When_RequestPathIsSignOut()
    {
        int refreshCalls = 0;
        RecordingRoleLookup lookup = new();
        var (events, context, signOuts, _) = Arrange((_, _) =>
        {
            refreshCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }, roleLookup: lookup, requestPath: "/SignOut");

        await events.ValidatePrincipal(context);

        Assert.Equal(0, refreshCalls);
        Assert.Null(lookup.AccessToken);
        Assert.Equal(0, signOuts.Count);
    }

    [Fact]
    public async Task Should_SkipTokenRefresh_When_TokenIsNotExpiringWithinOneMinute()
    {
        int refreshCalls = 0;
        RecordingRoleLookup lookup = new();
        var (events, context, _, _) = Arrange((_, _) =>
        {
            refreshCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }, roleLookup: lookup, expiresAt: Clock.GetUtcNow().AddMinutes(5));

        await events.ValidatePrincipal(context);

        Assert.Equal(0, refreshCalls);
        Assert.Equal("old-access", lookup.AccessToken);
        Assert.NotNull(context.Principal);
    }

    [Fact]
    public async Task Should_SignOut_When_RefreshTokenIsMissingAndTokenIsExpired()
    {
        int refreshCalls = 0;
        var (events, context, signOuts, _) = Arrange((_, _) =>
        {
            refreshCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }, refreshToken: null);

        await events.ValidatePrincipal(context);

        Assert.Equal(0, refreshCalls);
        Assert.Null(context.Principal);
        Assert.Equal(1, signOuts.Count);
    }

    [Fact]
    public async Task Should_MarkUnavailableWithoutSignOut_When_RoleLookupThrows()
    {
        var (events, context, signOuts, _) = Arrange((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)),
            roleLookup: new ThrowingRoleLookup(new HttpRequestException("lookup down")),
            expiresAt: Clock.GetUtcNow().AddMinutes(5));

        await events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        Assert.Equal(0, signOuts.Count);
        Assert.True(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
    }

    [Fact]
    public async Task Should_MarkUnavailableWithoutSignOut_When_RoleLookupTimesOutWithoutTheCallerCancelling()
    {
        var (events, context, signOuts, _) = Arrange((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)),
            roleLookup: new ThrowingRoleLookup(new TaskCanceledException("timed out", new TimeoutException())),
            expiresAt: Clock.GetUtcNow().AddMinutes(5));

        await events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        Assert.Equal(0, signOuts.Count);
        Assert.True(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_CallerCancelsDuringRoleLookup()
    {
        using CancellationTokenSource aborted = new();
        var (events, context, signOuts, _) = Arrange((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)),
            roleLookup: new ThrowingRoleLookup(new OperationCanceledException(aborted.Token)),
            expiresAt: Clock.GetUtcNow().AddMinutes(5));
        context.HttpContext.RequestAborted = aborted.Token;
        await aborted.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => events.ValidatePrincipal(context));

        Assert.Equal(0, signOuts.Count);
        Assert.False(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
    }

    [Fact]
    public async Task Should_SignOut_When_RoleLookupRejectsToken()
    {
        var (events, context, signOuts, _) = Arrange((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)),
            roleLookup: new FixedRoleLookup(StaffRoleLookupResult.Rejected),
            expiresAt: Clock.GetUtcNow().AddMinutes(5));

        await events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        Assert.Equal(1, signOuts.Count);
        Assert.False(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
    }

    [Fact]
    public async Task Should_ReplaceRolesRecordRemovedRoleClaimAndClearUnpermittedArea_When_RolesChange()
    {
        var (events, context, signOuts, areas) = Arrange((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)),
            roleLookup: new FixedRoleLookup(StaffRoleLookupResult.Found([BusinessRoles.FieldSalesperson])),
            expiresAt: Clock.GetUtcNow().AddMinutes(5),
            initialRoles: [BusinessRoles.HeadOfficeUser]);

        await events.ValidatePrincipal(context);

        Assert.Equal(0, signOuts.Count);
        Assert.True(context.ShouldRenew);
        Assert.NotNull(context.Principal);
        Assert.True(context.Principal.IsInRole(BusinessRoles.FieldSalesperson));
        Assert.False(context.Principal.IsInRole(BusinessRoles.HeadOfficeUser));
        Assert.True(context.Principal.HasClaim(StaffCookieEvents.RemovedRoleClaimType, BusinessRoles.HeadOfficeUser));
        Assert.Equal(1, areas.ClearCalls);
    }

    [Theory]
    [InlineData("GET", false)]
    [InlineData("POST", true)]
    public async Task Should_RedirectToAccessChangedWithState_When_AreaRoleWasRemoved(string method, bool expectedWasWrite)
    {
        ServiceCollection services = new();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        using ServiceProvider serviceProvider = services.BuildServiceProvider();
        AccessChangedTokenService tokens = new(serviceProvider.GetRequiredService<IDataProtectionProvider>(), Clock);
        StaffCookieEvents events = new(
            new OneClientFactory(new HttpClient(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))))),
            new ConfigurationBuilder().Build(),
            Clock,
            new RecordingRoleLookup(),
            new RecordingStaffAreaService(serviceProvider, Clock),
            tokens,
            NullLogger<StaffCookieEvents>.Instance);
        DefaultHttpContext httpContext = new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("sub", "staff-1"),
                new Claim(StaffCookieEvents.RemovedRoleClaimType, StaffRoles.HeadOfficeUser)
            ], "Cookies"))
        };
        httpContext.Request.Method = method;
        httpContext.Request.Path = "/HeadOffice/Categories";
        RedirectContext<CookieAuthenticationOptions> redirectContext = new(
            httpContext,
            new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler)),
            new CookieAuthenticationOptions(),
            new AuthenticationProperties(),
            "/Account/AccessDenied");

        await events.RedirectToAccessDenied(redirectContext);

        string location = httpContext.Response.Headers.Location.ToString();
        Assert.StartsWith("/AccessChanged?state=", location, StringComparison.Ordinal);
        string encodedToken = location["/AccessChanged?state=".Length..];
        AccessChangedState? decoded = tokens.Read(Uri.UnescapeDataString(encodedToken));
        Assert.NotNull(decoded);
        Assert.Equal("staff-1", decoded.Subject);
        Assert.Equal(StaffAreas.HeadOffice, decoded.AreaKey);
        Assert.Equal(expectedWasWrite, decoded.WasWrite);
    }

    [Fact]
    public async Task Should_FallbackToDefaultAccessDenied_When_RoleWasNotRecentlyRemoved()
    {
        ServiceCollection services = new();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        using ServiceProvider serviceProvider = services.BuildServiceProvider();
        AccessChangedTokenService tokens = new(serviceProvider.GetRequiredService<IDataProtectionProvider>(), Clock);
        StaffCookieEvents events = new(
            new OneClientFactory(new HttpClient(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))))),
            new ConfigurationBuilder().Build(),
            Clock,
            new RecordingRoleLookup(),
            new RecordingStaffAreaService(serviceProvider, Clock),
            tokens,
            NullLogger<StaffCookieEvents>.Instance);
        DefaultHttpContext httpContext = new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "staff-1")], "Cookies"))
        };
        httpContext.Request.Method = "GET";
        httpContext.Request.Path = "/HeadOffice/Categories";
        RedirectContext<CookieAuthenticationOptions> redirectContext = new(
            httpContext,
            new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler)),
            new CookieAuthenticationOptions(),
            new AuthenticationProperties(),
            "/Account/AccessDenied");

        await events.RedirectToAccessDenied(redirectContext);

        Assert.Equal("/Account/AccessDenied", httpContext.Response.Headers.Location.ToString());
    }

    private (StaffCookieEvents Events, CookieValidatePrincipalContext Context, RecordingAuthentication SignOuts, RecordingStaffAreaService Areas) Arrange(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply,
        IStaffRoleLookup? roleLookup = null,
        DateTimeOffset? expiresAt = null,
        string? refreshToken = "old-refresh",
        string? requestPath = null,
        string[]? initialRoles = null,
        string? missingSetting = null)
    {
        HttpClient client = new(new ReplyHandler(reply));
        RecordingAuthentication authentication = new();
        ServiceCollection services = new();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IAuthenticationService>(authentication);
        ServiceProvider serviceProvider = services.BuildServiceProvider();
        owned.Add(client);
        owned.Add(serviceProvider);
        RecordingStaffAreaService areas = new(serviceProvider, Clock);
        Dictionary<string, string?> settings = new()
        {
            ["Authentication:Authority"] = "https://localhost:7201",
            ["Authentication:ClientSecret"] = "server-secret"
        };
        if (missingSetting is not null) settings.Remove(missingSetting);
        StaffCookieEvents events = new(new OneClientFactory(client), new ConfigurationBuilder()
            .AddInMemoryCollection(settings).Build(), Clock, roleLookup ?? new RecordingRoleLookup(),
            areas,
            new AccessChangedTokenService(serviceProvider.GetRequiredService<IDataProtectionProvider>(), Clock),
            NullLogger<StaffCookieEvents>.Instance);
        List<AuthenticationToken> tokens =
        [
            new AuthenticationToken { Name = "access_token", Value = "old-access" },
            new AuthenticationToken { Name = "expires_at", Value = (expiresAt ?? Clock.GetUtcNow().AddSeconds(-1)).ToString("o") }
        ];
        if (refreshToken is not null)
            tokens.Add(new AuthenticationToken { Name = "refresh_token", Value = refreshToken });
        AuthenticationProperties properties = new();
        properties.StoreTokens(tokens);
        List<Claim> claims = [new Claim("sub", "staff-1")];
        if (initialRoles is not null)
            claims.AddRange(initialRoles.Select(role => new Claim("role", role)));
        AuthenticationTicket ticket = new(
            new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies", "name", "role")),
            properties, CookieAuthenticationDefaults.AuthenticationScheme);
        DefaultHttpContext httpContext = new() { RequestServices = serviceProvider };
        if (requestPath is not null)
            httpContext.Request.Path = requestPath;
        CookieValidatePrincipalContext context = new(httpContext,
            new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null,
                typeof(CookieAuthenticationHandler)), new CookieAuthenticationOptions(), ticket);
        return (events, context, authentication, areas);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingAuthentication : IAuthenticationService
    {
        public int Count { get; private set; }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            Count++;
            return Task.CompletedTask;
        }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => throw new NotSupportedException();
        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => throw new NotSupportedException();
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            throw new NotSupportedException();
    }

    private sealed class OneClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class RecordingStaffAreaService(IServiceProvider services, TimeProvider clock)
        : StaffAreaService(services, clock)
    {
        public int ClearCalls { get; private set; }

        public override Task ClearUnpermittedAreaAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
        {
            ClearCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedRoleLookup(StaffRoleLookupResult result) : IStaffRoleLookup
    {
        public Task<StaffRoleLookupResult> GetRolesAsync(
            string accessToken, string subject, CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private sealed class ThrowingRoleLookup(Exception exception) : IStaffRoleLookup
    {
        public Task<StaffRoleLookupResult> GetRolesAsync(
            string accessToken, string subject, CancellationToken cancellationToken) =>
            Task.FromException<StaffRoleLookupResult>(exception);
    }

    private sealed class RecordingRoleLookup : IStaffRoleLookup
    {
        public string? AccessToken { get; private set; }

        public Task<StaffRoleLookupResult> GetRolesAsync(
            string accessToken, string subject, CancellationToken cancellationToken)
        {
            AccessToken = accessToken;
            Assert.Equal("staff-1", subject);
            return Task.FromResult(StaffRoleLookupResult.Found([]));
        }
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public ReplyHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : this((request, _) => reply(request)) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => reply(request, cancellationToken);
    }
}
