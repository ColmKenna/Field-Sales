using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

/// <summary>
///     Verifies that the five per-concern client administration interfaces are registered as scoped
///     services and share the request's scoped <see cref="ConfigurationDbContext" /> instance.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ClientServiceRegistrationTests : IDisposable
{
    private readonly AdminWebFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Should_ResolveScopedClientServices_When_AllClientInterfacesRequestedInOneScope()
    {
        await _factory.RunInScopeAsync(sp =>
        {
            var overview = sp.GetRequiredService<IClientOverviewService>();
            var authentication = sp.GetRequiredService<IClientAuthenticationService>();
            var permissions = sp.GetRequiredService<IClientPermissionsService>();
            var secrets = sp.GetRequiredService<IClientSecretsService>();
            var tokenSettings = sp.GetRequiredService<IClientTokenSettingsService>();

            Assert.IsType<ClientOverviewService>(overview);
            Assert.IsType<ClientAuthenticationService>(authentication);
            Assert.IsType<ClientPermissionsService>(permissions);
            Assert.IsType<ClientSecretsService>(secrets);
            Assert.IsType<ClientTokenSettingsService>(tokenSettings);

            Assert.Same(overview, sp.GetRequiredService<IClientOverviewService>());
            Assert.Same(authentication, sp.GetRequiredService<IClientAuthenticationService>());
            Assert.Same(permissions, sp.GetRequiredService<IClientPermissionsService>());
            Assert.Same(secrets, sp.GetRequiredService<IClientSecretsService>());
            Assert.Same(tokenSettings, sp.GetRequiredService<IClientTokenSettingsService>());
            Assert.Same(
                sp.GetRequiredService<ConfigurationDbContext>(),
                sp.GetRequiredService<ConfigurationDbContext>());

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Should_ResolveDifferentInstances_When_RequestedInSeparateScopes()
    {
        IClientOverviewService? firstOverview = null;
        IClientAuthenticationService? firstAuth = null;
        IClientPermissionsService? firstPermissions = null;
        IClientSecretsService? firstSecrets = null;
        IClientTokenSettingsService? firstTokenSettings = null;
        ConfigurationDbContext? firstDb = null;

        await _factory.RunInScopeAsync(sp =>
        {
            firstOverview = sp.GetRequiredService<IClientOverviewService>();
            firstAuth = sp.GetRequiredService<IClientAuthenticationService>();
            firstPermissions = sp.GetRequiredService<IClientPermissionsService>();
            firstSecrets = sp.GetRequiredService<IClientSecretsService>();
            firstTokenSettings = sp.GetRequiredService<IClientTokenSettingsService>();
            firstDb = sp.GetRequiredService<ConfigurationDbContext>();
            return Task.CompletedTask;
        });

        await _factory.RunInScopeAsync(sp =>
        {
            Assert.NotSame(firstOverview, sp.GetRequiredService<IClientOverviewService>());
            Assert.NotSame(firstAuth, sp.GetRequiredService<IClientAuthenticationService>());
            Assert.NotSame(firstPermissions, sp.GetRequiredService<IClientPermissionsService>());
            Assert.NotSame(firstSecrets, sp.GetRequiredService<IClientSecretsService>());
            Assert.NotSame(firstTokenSettings, sp.GetRequiredService<IClientTokenSettingsService>());
            Assert.NotSame(firstDb, sp.GetRequiredService<ConfigurationDbContext>());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Should_ShareScopedConfigurationDbContext_When_SeparateClientInterfacesResolvedInOneScope()
    {
        string clientId = $"scoped-db-share-{Guid.NewGuid():N}";
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = clientId,
                ClientName = "Initial Name",
                RequireClientSecret = false,
                RequirePkce = true,
                AllowedGrantTypes = ["authorization_code"],
                RedirectUris = ["https://example.com/callback"],
                AccessTokenLifetime = 3600
            }.ToEntity());
            await db.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            IClientOverviewService overview = sp.GetRequiredService<IClientOverviewService>();
            IClientTokenSettingsService tokenSettings = sp.GetRequiredService<IClientTokenSettingsService>();

            var trackedClient = await db.Clients.SingleAsync(c => c.ClientId == clientId);

            AdminMutationResult basicsResult = await overview.UpdateClientBasicsAsync(
                ClientId.Create(clientId), "Updated Name", "Updated Description");
            Assert.True(basicsResult.Succeeded, basicsResult.ErrorMessage);
            Assert.Equal("Updated Name", trackedClient.ClientName);

            AdminMutationResult tokenResult = await tokenSettings.UpdateClientTokenSettingsAsync(
                ClientId.Create(clientId),
                new ClientTokenSettingsInputModel
                {
                    AccessTokenLifetime = TokenLifetime.FromSeconds(1800),
                    IdentityTokenLifetime = TokenLifetime.FromSeconds(300)
                });
            Assert.True(tokenResult.Succeeded, tokenResult.ErrorMessage);
            Assert.Equal(1800, trackedClient.AccessTokenLifetime);
        });
    }
}
