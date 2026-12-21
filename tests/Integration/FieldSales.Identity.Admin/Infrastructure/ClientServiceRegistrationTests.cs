using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

/// <summary>
///     ClientDetailsService is surfaced through five per-concern interfaces. Nothing else asserts
///     that they share one instance, and a registration that handed out several would give each its
///     own EF ChangeTracker - a page model could then read state a sibling had not yet saved.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ClientServiceRegistrationTests : IDisposable
{
    private readonly AdminWebFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Should_ResolveOneInstance_When_AllClientInterfacesRequestedInOneScope()
    {
        await _factory.RunInScopeAsync(sp =>
        {
            var overview = sp.GetRequiredService<IClientOverviewService>();
            var authentication = sp.GetRequiredService<IClientAuthenticationService>();
            var permissions = sp.GetRequiredService<IClientPermissionsService>();
            var secrets = sp.GetRequiredService<IClientSecretsService>();
            var tokenSettings = sp.GetRequiredService<IClientTokenSettingsService>();

            Assert.Same(overview, authentication);
            Assert.Same(overview, permissions);
            Assert.Same(overview, secrets);
            Assert.Same(overview, tokenSettings);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Should_ResolveDifferentInstances_When_RequestedInSeparateScopes()
    {
        IClientOverviewService? first = null;

        await _factory.RunInScopeAsync(sp =>
        {
            first = sp.GetRequiredService<IClientOverviewService>();
            return Task.CompletedTask;
        });

        await _factory.RunInScopeAsync(sp =>
        {
            var second = sp.GetRequiredService<IClientOverviewService>();
            Assert.NotSame(first, second);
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
