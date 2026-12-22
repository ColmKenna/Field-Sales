using System.Security.Claims;
using System.Text.Encodings.Web;
using FieldSales.Web.Catalogue;
using FieldSales.Web.Coverage;
using FieldSales.Web.Directory;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FieldSales.Web.Tests;

/// <summary>Owns the stubbed authentication <see cref="ServiceProvider"/> and <see cref="HttpClient"/> for Web API client unit tests.</summary>
internal sealed class StaffApiTestHost : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly AuthenticationCount _authentications = new();

    public StaffApiTestHost(HttpMessageHandler handler, string accessToken = "server-held-access-token")
    {
        ArgumentNullException.ThrowIfNull(handler);

        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(new TestAccessToken(accessToken))
            .AddSingleton(_authentications)
            .AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TokenHandler>("Test", _ => { })
            .Services
            .BuildServiceProvider();

        HttpContextAccessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext { RequestServices = _services }
        };
        Http = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("https://staff-api.test")
        };
    }

    public HttpClient Http { get; }

    public IHttpContextAccessor HttpContextAccessor { get; }

    /// <summary>How many times the request's authentication handler has run.</summary>
    public int Authentications => _authentications.Value;

    public DirectoryApiClient CreateDirectoryClient() => new(Http, HttpContextAccessor);

    public CoverageApiClient CreateCoverageClient() => new(Http, HttpContextAccessor);

    public CatalogueApiClient CreateCatalogueClient() => new(Http, HttpContextAccessor);

    public void Dispose()
    {
        try
        {
            Http.Dispose();
        }
        finally
        {
            _services.Dispose();
        }
    }

    private sealed record TestAccessToken(string Value);

    private sealed class AuthenticationCount
    {
        private int _value;
        public int Value => Volatile.Read(ref _value);
        public void Add() => Interlocked.Increment(ref _value);
    }

    private sealed class TokenHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        TestAccessToken token,
        AuthenticationCount authentications)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            authentications.Add();
            AuthenticationProperties properties = new();
            properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = token.Value }]);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity("Test")), properties, "Test")));
        }
    }
}
