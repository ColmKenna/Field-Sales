using System.Net;
using System.Security.Claims;
using System.Text;
using FieldSales.StaffAccess;
using FieldSales.Web.Data;
using FieldSales.Web.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class StaffCookieEventsTests : IDisposable
{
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
            }).Build(), TimeProvider.System, lookup,
            new StaffAreaService(UnusedDatabase(), TimeProvider.System),
            new AccessChangedTokenService(
                serviceProvider.GetRequiredService<IDataProtectionProvider>(), TimeProvider.System),
            NullLogger<StaffCookieEvents>.Instance);
        AuthenticationProperties properties = new();
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = "old-access" },
            new AuthenticationToken { Name = "refresh_token", Value = "old-refresh" },
            new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.UtcNow.AddSeconds(-1).ToString("o") }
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
        Assert.True(DateTimeOffset.Parse(context.Properties.GetTokenValue("expires_at")!) > DateTimeOffset.UtcNow);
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
        var (events, context, signOuts) = Arrange((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent("{\"error\":\"invalid_grant\"}")
        }));

        await events.ValidatePrincipal(context);

        Assert.Null(context.Principal);
        Assert.Equal(1, signOuts.Count);
        Assert.False(context.HttpContext.Items.ContainsKey(StaffCookieEvents.LookupUnavailableKey));
    }

    public static TheoryData<string> Outages => new() { "503", "500", "429", "network", "timeout", "bad-json", "no-token" };

    [Theory]
    [MemberData(nameof(Outages))]
    public async Task Should_KeepSessionAndAnswerUnavailable_When_IdentityHostCannotRefresh(string outage)
    {
        var (events, context, signOuts) = Arrange((_, _) => outage switch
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
        var (events, context, signOuts) = Arrange((_, token) =>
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

    private (StaffCookieEvents Events, CookieValidatePrincipalContext Context, RecordingAuthentication SignOuts) Arrange(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
    {
        HttpClient client = new(new ReplyHandler(reply));
        RecordingAuthentication authentication = new();
        ServiceCollection services = new();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IAuthenticationService>(authentication);
        ServiceProvider serviceProvider = services.BuildServiceProvider();
        owned.Add(client);
        owned.Add(serviceProvider);
        StaffCookieEvents events = new(new OneClientFactory(client), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Authority"] = "https://localhost:7201",
                ["Authentication:ClientSecret"] = "server-secret"
            }).Build(), TimeProvider.System, new RecordingRoleLookup(),
            new StaffAreaService(UnusedDatabase(), TimeProvider.System),
            new AccessChangedTokenService(serviceProvider.GetRequiredService<IDataProtectionProvider>(), TimeProvider.System),
            NullLogger<StaffCookieEvents>.Instance);
        AuthenticationProperties properties = new();
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = "old-access" },
            new AuthenticationToken { Name = "refresh_token", Value = "old-refresh" },
            new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.UtcNow.AddSeconds(-1).ToString("o") }
        ]);
        AuthenticationTicket ticket = new(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "staff-1")], "Cookies")),
            properties, CookieAuthenticationDefaults.AuthenticationScheme);
        CookieValidatePrincipalContext context = new(new DefaultHttpContext { RequestServices = serviceProvider },
            new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null,
                typeof(CookieAuthenticationHandler)), new CookieAuthenticationOptions(), ticket);
        return (events, context, authentication);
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

    // Role lookups in these tests change no roles, so the area service never touches its database.
    private static StaffWebDbContext UnusedDatabase() => new(new DbContextOptionsBuilder<StaffWebDbContext>().Options);

    private sealed class OneClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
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
