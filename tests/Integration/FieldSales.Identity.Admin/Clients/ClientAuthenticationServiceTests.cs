using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Validation;
using Microsoft.Extensions.DependencyInjection;
using Client = Duende.IdentityServer.Models.Client;
using Secret = Duende.IdentityServer.Models.Secret;

namespace FieldSales.Identity.Admin.Tests.Clients;

[Trait("Category", "Integration")]
public class ClientAuthenticationServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientAuthenticationServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedClientAsync(Client client)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(client.ToEntity());
            await configDb.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task GetClientAuthentication_BlankDisplayName_UsesIdAndPreservesLogoutUris()
    {
        string id = $"auth-{Guid.NewGuid():N}";
        await SeedClientAsync(new Client
        {
            ClientId = id,
            ClientName = " ",
            AllowedGrantTypes = ["authorization_code"],
            PostLogoutRedirectUris = ["https://example.com/logout"]
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IClientAuthenticationService>();
            var result = await service.GetClientAuthenticationAsync(ClientId.Create(id));

            Assert.NotNull(result);
            Assert.Equal(id, result.ClientName);
            Assert.Equal("https://example.com/logout", Assert.Single(result.PostLogoutRedirectUris));
        });
    }

    [Fact]
    public async Task UpdateTokenSettings_WithoutOfflineAccess_AcceptsMissingRefreshSettings()
    {
        string id = $"tokens-{Guid.NewGuid():N}";
        await SeedClientAsync(new Client
        {
            ClientId = id,
            ClientName = "Sales",
            RequireClientSecret = false,
            RequirePkce = true,
            AllowedGrantTypes = ["authorization_code"],
            RedirectUris = ["https://example.com/cb"]
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IClientTokenSettingsService>();
            var result = await service.UpdateClientTokenSettingsAsync(ClientId.Create(id), new()
            {
                AccessTokenLifetime = TokenLifetime.FromMinutes(10),
                IdentityTokenLifetime = TokenLifetime.FromMinutes(5),
                AllowOfflineAccess = false,
                RefreshToken = null!
            });

            Assert.True(result.Succeeded, result.ErrorMessage);
        });
        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IClientTokenSettingsService>();
            var settings = await service.GetClientTokenSettingsAsync(ClientId.Create(id));
            Assert.NotNull(settings);
            Assert.False(settings.AllowOfflineAccess);
            Assert.Equal(600, settings.AccessTokenLifetime.Seconds);
        });
    }

    [Fact]
    public async Task UpdateTokenSettings_MissingClientReturnsNotFound()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IClientTokenSettingsService>();
            var result = await service.UpdateClientTokenSettingsAsync(ClientId.Create($"missing-{Guid.NewGuid():N}"),
                new() { AccessTokenLifetime = TokenLifetime.FromMinutes(5), IdentityTokenLifetime = TokenLifetime.FromMinutes(5) });

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task GetClientAuthenticationAsync_NonExistentClient_ReturnsNull()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result =
                await service.GetClientAuthenticationAsync(ClientId.Create("non-existent-client-id-xyz"));
            Assert.Null(result);
        });
    }

    [Fact]
    public async Task GetClientAuthenticationAsync_ExistingClient_ReturnsCurrentConfiguration()
    {
        string clientId = "auth-client-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Authentication Test Client",
            RequirePkce = true,
            RequireClientSecret = true,
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
            AllowedCorsOrigins = new List<string> { "https://localhost:5001" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.True(result!.RequirePkce);
            Assert.True(result.RequireClientSecret);
            Assert.Equal(new[] { "authorization_code" }, result.GrantTypes);
            Assert.Equal(new[] { "https://localhost:5001/signin-oidc" }, result.RedirectUris);
            Assert.Equal(new[] { "https://localhost:5001" }, result.AllowedCorsOrigins);
            Assert.False(result.HasDrifted);
        });
    }

    [Fact]
    public async Task UpdateClientAuthenticationAsync_AddsAndRemovesRedirectUrisAndCorsOrigins()
    {
        string clientId = "auth-update-uris-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "URI Update Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://old.example.com/callback" },
            AllowedCorsOrigins = new List<string>(),
            ClientSecrets = new List<Secret> { new("secret".Sha256()) }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();

            var input = new ClientAuthenticationInputModel
            {
                RequirePkce = true,
                RequireClientSecret = true,
                GrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://new.example.com/callback" },
                CorsOrigins = new List<string> { "https://new.example.com" }
            };

            AdminMutationResult updateResult =
                await service.UpdateClientAuthenticationAsync(ClientId.Create(clientId), input);
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Equal(new[] { "https://new.example.com/callback" }, result!.RedirectUris);
            Assert.DoesNotContain("https://old.example.com/callback", result.RedirectUris);
            Assert.Equal(new[] { "https://new.example.com" }, result.AllowedCorsOrigins);
        });
    }

    [Fact]
    public async Task UpdateClientAuthenticationAsync_ChangesGrantTypes()
    {
        string clientId = "auth-update-grants-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Grant Type Update Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            ClientSecrets = new List<Secret> { new("secret".Sha256()) }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();

            var input = new ClientAuthenticationInputModel
            {
                RequirePkce = false,
                RequireClientSecret = true,
                GrantTypes = new List<string> { "client_credentials" },
                RedirectUris = new List<string>(),
                CorsOrigins = new List<string>()
            };

            AdminMutationResult updateResult =
                await service.UpdateClientAuthenticationAsync(ClientId.Create(clientId), input);
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Equal(new[] { "client_credentials" }, result!.GrantTypes);
        });
    }

    [Fact]
    public async Task UpdateClientAuthenticationAsync_NonExistentClient_ReturnsFalse()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            AdminMutationResult result = await service.UpdateClientAuthenticationAsync(
                ClientId.Create("unknown-client"), new ClientAuthenticationInputModel
                {
                    GrantTypes = new List<string> { "client_credentials" }
                });

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task GetClientAuthenticationAsync_NoPresetRecorded_HasNoDrift()
    {
        // Legacy/manually-created client with no admin:preset ClientProperty - nothing to drift from.
        string clientId = "auth-legacy-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Legacy Client",
            RequirePkce = false,
            RequireClientSecret = false,
            AllowedGrantTypes = new List<string> { "implicit" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.False(result!.HasDrifted);
            Assert.Null(result.DriftDetails);
        });
    }

    [Fact]
    public async Task GetClientAuthenticationAsync_ConfigMatchesRecordedPreset_HasNoDrift()
    {
        string clientId = "auth-matching-preset-" + Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client entity = new Client
            {
                ClientId = clientId,
                ClientName = "Matching Preset Client",
                RequirePkce = true,
                RequireClientSecret = true,
                AllowedGrantTypes = new List<string> { "authorization_code" }
            }.ToEntity();
            entity.Properties.Add(new ClientProperty
            {
                Key = ClientCreateService.PresetPropertyKey,
                Value = "web"
            });
            configDb.Clients.Add(entity);
            await configDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.False(result!.HasDrifted);
        });
    }

    [Fact]
    public async Task GetClientAuthenticationAsync_ConfigDivergesFromRecordedPreset_HasDrift()
    {
        string clientId = "auth-drifted-preset-" + Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            // Created as "web" preset (PKCE + secret required, authorization_code) but later
            // reconfigured to drop the client secret requirement - a real-world drift scenario.
            Duende.IdentityServer.EntityFramework.Entities.Client entity = new Client
            {
                ClientId = clientId,
                ClientName = "Drifted Preset Client",
                RequirePkce = true,
                RequireClientSecret = false,
                AllowedGrantTypes = new List<string> { "authorization_code" }
            }.ToEntity();
            entity.Properties.Add(new ClientProperty
            {
                Key = ClientCreateService.PresetPropertyKey,
                Value = "web"
            });
            configDb.Clients.Add(entity);
            await configDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.True(result!.HasDrifted);
            Assert.Contains("Client secret", result.DriftDetails);
        });
    }
}
