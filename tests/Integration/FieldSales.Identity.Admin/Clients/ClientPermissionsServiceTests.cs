using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Duende.IdentityServer.Models.HashExtensions;
using ApiScopeModel = Duende.IdentityServer.Models.ApiScope;
using ClientModel = Duende.IdentityServer.Models.Client;
using IdentityResourceModel = Duende.IdentityServer.Models.IdentityResource;

namespace FieldSales.Identity.Admin.Tests.Clients;

[Trait("Category", "Integration")]
public class ClientPermissionsServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientPermissionsServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedScopesAsync(string tag)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();

            if (!await configDb.IdentityResources.AnyAsync(r => r.Name == "openid"))
            {
                configDb.IdentityResources.Add(
                    new IdentityResourceModel("openid", new List<string> { "sub" }).ToEntity());
                configDb.IdentityResources.Add(new IdentityResourceModel("profile", new List<string> { "name" })
                    .ToEntity());
            }

            configDb.ApiScopes.Add(new ApiScopeModel($"{tag}.read", "Read Access").ToEntity());
            configDb.ApiScopes.Add(new ApiScopeModel($"{tag}.write", "Write Access").ToEntity());
            await configDb.SaveChangesAsync();
        });
    }

    private async Task SeedClientAsync(ClientModel client)
    {
        Client entity = client.ToEntity();
        bool isM2M = client.AllowedGrantTypes.Contains("client_credentials");

        if (isM2M)
        {
            entity.RequireClientSecret = true;
            entity.RequirePkce = false;
            entity.ClientSecrets = new List<ClientSecret>
            {
                new() { Value = "secret".Sha256(), Type = "SharedSecret" }
            };
        }
        else
        {
            entity.RequireClientSecret = false;
            entity.RequirePkce = true;
            if (entity.AllowedGrantTypes.Any(g => g.GrantType == "authorization_code") &&
                (entity.RedirectUris == null || entity.RedirectUris.Count == 0))
                entity.RedirectUris = new List<ClientRedirectUri>
                    { new() { RedirectUri = "https://example.com/callback" } };
        }

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(entity);
            await configDb.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task GetClientPermissionsAsync_NonExistentClient_ReturnsNull()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result =
                await service.GetClientPermissionsAsync(ClientId.Create("non-existent-client-id-xyz"));
            Assert.Null(result);
        });
    }

    [Fact]
    public async Task GetClientPermissionsAsync_ExistingClient_ReturnsAllowedAndAvailableScopes()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-get-permissions";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Get Permissions Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.Equal(clientId, result!.ClientId);
            Assert.True(result.IsInteractive);
            Assert.Contains("openid", result.AllowedScopes);
            Assert.Contains($"{tag}.read", result.AllowedScopes);
            Assert.Contains($"{tag}.write", result.AvailableApiScopes);
        });
    }

    [Fact]
    public async Task GetClientPermissionsAsync_UsesAdditiveSplitQueries_When_ClientHasMultipleCollections()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-split-permissions";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Split Permissions Client",
            AllowedGrantTypes = new List<string> { "authorization_code", "client_credentials" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.True(result.IsInteractive);
            Assert.Equal(new[] { "openid", $"{tag}.read" }, result.AllowedScopes);
        });

        Assert.Equal(5, _factory.ConfigurationCommands.ReadCount);
    }

    [Fact]
    public async Task GetClientPermissionsAsync_M2MClient_SetsIsInteractiveToFalse()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-m2m-permissions";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "M2M Client",
            AllowedGrantTypes = new List<string> { "client_credentials" },
            AllowedScopes = new List<string> { $"{tag}.read" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.False(result!.IsInteractive);
            Assert.Empty(result.AvailableIdentityScopes);
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_InteractiveClient_EnforcesOpenIdEvenWhenOmitted()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-enforce-openid";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Enforce OpenId Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();

            AdminMutationResult updateResult = await service.UpdateClientPermissionsAsync(ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { $"{tag}.read" }));
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Contains("openid", result!.AllowedScopes);
            Assert.Contains($"{tag}.read", result.AllowedScopes);
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_M2MClient_StripsIdentityScopesEvenIfSubmitted()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-strip-identity";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Strip Identity Client",
            AllowedGrantTypes = new List<string> { "client_credentials" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();

            AdminMutationResult updateResult = await service.UpdateClientPermissionsAsync(ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", "profile", $"{tag}.write" }));
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.DoesNotContain("openid", result!.AllowedScopes);
            Assert.DoesNotContain("profile", result.AllowedScopes);
            Assert.Contains($"{tag}.write", result.AllowedScopes);
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_AddsAndRemovesApiScopes()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-add-remove-api";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Add Remove API Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();

            AdminMutationResult updateResult = await service.UpdateClientPermissionsAsync(ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", $"{tag}.write" }));
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Contains($"{tag}.write", result!.AllowedScopes);
            Assert.DoesNotContain($"{tag}.read", result.AllowedScopes);
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_NonExistentClient_ReturnsFalse()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create("non-existent-client-id-xyz"), ScopeSet.FromStrings(new[] { "openid" }));
            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_UnknownScope_IsFieldKeyedAndDoesNotMutate()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);
        string clientId = $"{tag}-unknown-scope";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Unknown Scope Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", "scope.that.is.not.configured" }));

            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.ContainsKey("Input.AllowedScopes"));

            Client persisted = await sp.GetRequiredService<ConfigurationDbContext>().Clients
                .AsNoTracking().Include(client => client.AllowedScopes)
                .SingleAsync(client => client.ClientId == clientId);
            Assert.Equal(
                new[] { "openid", $"{tag}.read" }.OrderBy(scope => scope),
                persisted.AllowedScopes.Select(scope => scope.Scope).OrderBy(scope => scope));
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_EmptyClientId_ReturnsValidationFailure()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create("   "),
                ScopeSet.FromStrings(["openid"]));

            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.ContainsKey("Id"));
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_ScopeExceedsMaxLength_ReturnsValidationFailure()
    {
        string tooLongScope = new('a', ValidationConstants.MaxScopeNameLength + 1);
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create("any-client"),
                ScopeSet.FromStrings([tooLongScope]));

            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.ContainsKey("Input.AllowedScopes"));
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_InteractiveClientWithoutOpenIdResource_RollsBackAndAuditsDenial()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(connection)
            .Options;
        var storeOptions = new ConfigurationStoreOptions();
        using var configDb = new ConfigurationDbContext(options) { StoreOptions = storeOptions };
        await configDb.Database.EnsureCreatedAsync();

        configDb.ApiScopes.Add(new ApiScopeModel("sales.read", "Read").ToEntity());
        Client entity = new ClientModel
        {
            ClientId = "interactive-no-openid",
            ClientName = "Interactive No OpenId",
            AllowedGrantTypes = ["authorization_code"],
            AllowedScopes = ["sales.read"]
        }.ToEntity();
        entity.RequireClientSecret = false;
        entity.RequirePkce = true;
        entity.RedirectUris = [new ClientRedirectUri { RedirectUri = "https://example.com/callback" }];
        configDb.Clients.Add(entity);
        await configDb.SaveChangesAsync();

        var auditWriter = new RecordingAuditWriter();
        var service = new ClientDetailsService(
            configDb,
            auditWriter,
            new StubClientConfigurationValidator(),
            TimeProvider.System);

        AdminMutationResult result = await service.UpdateClientPermissionsAsync(
            ClientId.Create("interactive-no-openid"),
            ScopeSet.FromStrings(["sales.read"]));

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Contains("openid", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(auditWriter.Events, e =>
            e.Action == AuditAction.UpdatePermissions
            && e.Outcome == AuditOutcome.Denied
            && e.ReasonCode == AuditReasonCode.ValidationFailed
            && e.TargetName == "Interactive No OpenId");
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_DuendeValidationFails_RollsBackAndDoesNotMutate()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(connection)
            .Options;
        var storeOptions = new ConfigurationStoreOptions();
        using var configDb = new ConfigurationDbContext(options) { StoreOptions = storeOptions };
        await configDb.Database.EnsureCreatedAsync();

        configDb.IdentityResources.Add(new IdentityResourceModel("openid", ["sub"]).ToEntity());
        configDb.ApiScopes.Add(new ApiScopeModel("sales.read", "Read").ToEntity());
        configDb.ApiScopes.Add(new ApiScopeModel("sales.write", "Write").ToEntity());
        Client entity = new ClientModel
        {
            ClientId = "duende-invalid-client",
            ClientName = "Duende Invalid Client",
            AllowedGrantTypes = ["authorization_code"],
            AllowedScopes = ["openid", "sales.read"]
        }.ToEntity();
        entity.RequireClientSecret = false;
        entity.RequirePkce = true;
        entity.RedirectUris = [new ClientRedirectUri { RedirectUri = "https://example.com/callback" }];
        configDb.Clients.Add(entity);
        await configDb.SaveChangesAsync();

        var auditWriter = new RecordingAuditWriter();
        var service = new ClientDetailsService(
            configDb,
            auditWriter,
            new StubClientConfigurationValidator("Simulated Duende validation failure."),
            TimeProvider.System);

        AdminMutationResult result = await service.UpdateClientPermissionsAsync(
            ClientId.Create("duende-invalid-client"),
            ScopeSet.FromStrings(["openid", "sales.write"]));

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal("Simulated Duende validation failure.", result.ErrorMessage);
        Assert.True(result.Errors.ContainsKey("Input.AllowedScopes"));

        Client persisted = await configDb.Clients
            .AsNoTracking()
            .Include(c => c.AllowedScopes)
            .SingleAsync(c => c.ClientId == "duende-invalid-client");
        Assert.Equal(
            new[] { "openid", "sales.read" },
            persisted.AllowedScopes.Select(s => s.Scope).OrderBy(s => s));
    }

    private sealed class RecordingAuditWriter : IAuditWriter
    {
        public List<AdminAuditEvent> Events { get; } = [];

        public Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class StubClientConfigurationValidator(string? errorMessage = null) : IClientConfigurationValidator
    {
        public Task ValidateAsync(ClientConfigurationValidationContext context, CancellationToken cancellationToken = default)
        {
            if (errorMessage is not null)
                context.SetError(errorMessage);
            return Task.CompletedTask;
        }
    }
}