using System.Collections.Concurrent;
using System.Security.Claims;
using System.Net;
using System.Net.Http.Json;
using FieldSales.StaffAccess;
using FieldSales.Web.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace FieldSales.Web.Tests;

// Runs the website with its real cookie, ticket store, role policies and pages. Only the
// successful OIDC callback is replaced by a test-only endpoint that issues the same principal.
public sealed class StaffWebsiteFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly HttpMessageHandler? _catalogueHandler;
    private readonly string _accessToken;
    public TestStaffRoleLookup Roles { get; } = new();
    public TestCatalogueHandler Catalogue { get; } = new();

    public StaffWebsiteFactory(HttpMessageHandler? catalogueHandler = null,
        string accessToken = "test-access-token")
    {
        _catalogueHandler = catalogueHandler;
        _accessToken = accessToken;
        _connection.Open();
    }

    public HttpClient CreateBrowser() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost")
    });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Authentication:Authority"] = "https://localhost:7201",
                ["Authentication:ClientSecret"] = "test-secret",
                ["StaffApi:BaseUrl"] = "https://staff-api.test",
                ["ConnectionStrings:StaffWebDb"] = "Server=localhost;Database=unused;User Id=sa;Password=unused;TrustServerCertificate=True"
            }));
        builder.ConfigureTestServices(services =>
        {
            // Exercise the real retry decisions without waiting through production backoff.
            // Retry policy itself is also covered by CatalogueHttpContractTests.
            services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
            {
                options.Retry.Delay = TimeSpan.Zero;
                options.Retry.UseJitter = false;
            });
            services.RemoveAll<StaffWebDbContext>();
            services.AddScoped(_ => new StaffWebDbContext(
                new DbContextOptionsBuilder<StaffWebDbContext>().UseSqlite(_connection).Options));
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddHttpClient(FieldSales.Web.Security.StaffCookieEvents.TokenClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new TestStaffApiHandler());
            services.AddHttpClient<FieldSales.Web.Catalogue.CatalogueApiClient>()
                .ConfigurePrimaryHttpMessageHandler(() => _catalogueHandler ?? Catalogue);
            services.AddHttpClient<FieldSales.Web.Directory.DirectoryApiClient>()
                .ConfigurePrimaryHttpMessageHandler(() => _catalogueHandler ?? Catalogue);
            services.AddHttpClient<FieldSales.Web.Coverage.CoverageApiClient>()
                .ConfigurePrimaryHttpMessageHandler(() => _catalogueHandler ?? Catalogue);
            services.RemoveAll<IStaffRoleLookup>();
            services.AddSingleton(Roles);
            services.AddSingleton<IStaffRoleLookup>(Roles);
            services.AddSingleton<IStartupFilter>(new TestSignInStartupFilter(_accessToken));
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                    new OpenIdConnectConfiguration
                    {
                        Issuer = "https://localhost:7201",
                        AuthorizationEndpoint = "https://localhost:7201/connect/authorize",
                        EndSessionEndpoint = "https://localhost:7201/connect/endsession"
                    });
            });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        IHost host = base.CreateHost(builder);
        using IServiceScope scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<StaffWebDbContext>().Database.EnsureCreated();
        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }

    private sealed class TestSignInStartupFilter(string accessToken) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuePipeline) =>
            {
                if (context.Request.Path != "/__test/sign-in")
                {
                    await continuePipeline();
                    return;
                }

                string subject = context.Request.Query["subject"].ToString();
                string[] roles = context.Request.Query["roles"].ToString()
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (string.IsNullOrWhiteSpace(subject) || roles.Length == 0)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                context.RequestServices.GetRequiredService<TestStaffRoleLookup>().SetRoles(subject, roles);

                Claim[] claims =
                [
                    new("sub", subject),
                    new("name", subject),
                    .. roles.Select(role => new Claim("role", role))
                ];
                ClaimsPrincipal user = new(new ClaimsIdentity(claims,
                    CookieAuthenticationDefaults.AuthenticationScheme, "name", "role"));
                AuthenticationProperties properties = new()
                {
                    ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1)
                };
                properties.StoreTokens(
                [
                    new AuthenticationToken
                    {
                        Name = "access_token",
                        Value = accessToken
                    },
                    new AuthenticationToken
                    {
                        Name = "expires_at",
                        Value = DateTimeOffset.UtcNow.AddHours(1).ToString("o")
                    }
                ]);
                await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, user, properties);
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            });
            next(app);
        };
    }
}
