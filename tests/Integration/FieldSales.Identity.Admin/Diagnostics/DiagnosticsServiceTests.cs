using System.Security.Claims;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Services.Diagnostics;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FieldSales.Identity.Admin.Tests.Diagnostics;

/// <summary>
///     Exercises <see cref="DiagnosticsService" /> against the real (SQLite in-memory) DI container.
///     Covers the healthy path for all three stores plus signing key material; a genuine store
///     failure is exercised at the integration-test level instead (mocked IDiagnosticsService),
///     since forcing a connection failure against the shared test fixture isn't practical.
/// </summary>
[Trait("Category", "Integration")]
public class DiagnosticsServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public DiagnosticsServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetDiagnosticsAsync_AllStoresConnectable_ReportsHealthyForEachStore()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.Equal(3, result.StoreHealth.Count);
            Assert.All(result.StoreHealth, s => Assert.True(s.IsHealthy));
            Assert.Contains(result.StoreHealth, s => s.Name == "Identity Store");
            Assert.Contains(result.StoreHealth, s => s.Name == "Configuration Store");
            Assert.Contains(result.StoreHealth, s => s.Name == "Operational Store");
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ReturnsActiveSigningKeyAndValidationKeys()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.False(string.IsNullOrWhiteSpace(result.SigningKeyId));
            Assert.False(string.IsNullOrWhiteSpace(result.SigningAlgorithm));

            Assert.NotEmpty(result.ActiveValidationKeys);
            Assert.Contains(result.ActiveValidationKeys, k => k.KeyId == result.SigningKeyId);
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_UserHoldingReservedClaim_IsReportedForRemediation()
    {
        // Written straight through UserManager, i.e. the way a claim could have arrived before the
        // admin editor started refusing reserved types.
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = $"{tag}-reserved-claim-holder",
                Email = $"{tag}@sales.local",
                FullName = "Reserved Claim Holder"
            };
            Assert.True((await userManager.CreateAsync(user, "Password123!")).Succeeded);

            // The role claim type this deployment actually authorizes on - Duende's
            // AddAspNetIdentity rewrites it to the JWT short form, so it is not ClaimTypes.Role.
            string roleClaimType =
                sp.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.RoleClaimType;
            await userManager.AddClaimAsync(user, new Claim(roleClaimType, Config.SysAdminRole));
            await userManager.AddClaimAsync(user, new Claim("dept", "Engineering"));

            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            ReservedClaimHolder holder = Assert.Single(result.ReservedClaimHolders, h => h.UserId == user.Id);
            Assert.Equal(roleClaimType, holder.ClaimType);
            Assert.Equal(Config.SysAdminRole, holder.ClaimValue);
            Assert.Equal(user.UserName, holder.UserName);

            // The ordinary claim on the same user must not be reported.
            Assert.DoesNotContain(result.ReservedClaimHolders, h => h.ClaimType == "dept");
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_OnlyOrdinaryClaims_ReportsNoReservedHolders()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = $"{tag}-ordinary-claim-holder",
                Email = $"{tag}@sales.local",
                FullName = "Ordinary Claim Holder"
            };
            Assert.True((await userManager.CreateAsync(user, "Password123!")).Succeeded);
            await userManager.AddClaimAsync(user, new Claim("team", "Platform"));

            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.DoesNotContain(result.ReservedClaimHolders, h => h.UserId == user.Id);
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_SigningCredentialsThrow_ReportsErrorFallback()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            var service = CreateDiagnosticsService(
                sp,
                keyMaterialService: new StubKeyMaterialService(
                    getSigningCredentials: () => throw new InvalidOperationException("Signing boom"),
                    getValidationKeys: () => Task.FromResult<IReadOnlyCollection<SecurityKeyInfo>>([])));

            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.Equal("(error)", result.SigningKeyId);
            Assert.Equal("(error)", result.SigningAlgorithm);
            Assert.Empty(result.ActiveValidationKeys);
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ValidationKeysThrow_ReturnsEmptyList()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            var service = CreateDiagnosticsService(
                sp,
                keyMaterialService: new StubKeyMaterialService(
                    getSigningCredentials: () => Task.FromResult<SigningCredentials?>(null),
                    getValidationKeys: () => throw new InvalidOperationException("Validation boom")));

            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.Null(result.SigningKeyId);
            Assert.Null(result.SigningAlgorithm);
            Assert.Empty(result.ActiveValidationKeys);
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ValidationKeyWithoutKeyId_UsesUnknownFallback()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            var unnamedKey = new SymmetricSecurityKey(new byte[32]) { KeyId = null };
            var service = CreateDiagnosticsService(
                sp,
                keyMaterialService: new StubKeyMaterialService(
                    getSigningCredentials: () => Task.FromResult<SigningCredentials?>(null),
                    getValidationKeys: () => Task.FromResult<IReadOnlyCollection<SecurityKeyInfo>>(
                        [new SecurityKeyInfo { Key = unnamedKey, SigningAlgorithm = "HS256" }])));

            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            SigningKeySummary summary = Assert.Single(result.ActiveValidationKeys);
            Assert.Equal("(unknown)", summary.KeyId);
            Assert.Equal("HS256", summary.Algorithm);
            Assert.False(summary.IsX509Certificate);
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ReservedClaimQueryThrows_ReturnsEmptyList()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            var service = CreateDiagnosticsService(
                sp,
                identityStore: new ThrowingClaimsIdentityDiagnosticsStore());

            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.Empty(result.ReservedClaimHolders);
            Assert.Equal(3, result.StoreHealth.Count);
        });
    }

    private static DiagnosticsService CreateDiagnosticsService(
        IServiceProvider sp,
        IIdentityDiagnosticsStore? identityStore = null,
        IKeyMaterialService? keyMaterialService = null) =>
        new(
            identityStore ?? sp.GetRequiredService<IIdentityDiagnosticsStore>(),
            sp.GetRequiredService<ConfigurationDbContext>(),
            sp.GetRequiredService<FieldSalesPersistedGrantDbContext>(),
            keyMaterialService ?? sp.GetRequiredService<IKeyMaterialService>(),
            sp.GetRequiredService<ReservedClaimTypePolicy>(),
            NullLogger<DiagnosticsService>.Instance);

    private sealed class StubKeyMaterialService(
        Func<Task<SigningCredentials?>> getSigningCredentials,
        Func<Task<IReadOnlyCollection<SecurityKeyInfo>>> getValidationKeys) : IKeyMaterialService
    {
        public Task<SigningCredentials> GetSigningCredentialsAsync(
            IEnumerable<string>? allowedAlgorithms = null,
            CancellationToken cancellationToken = default) =>
            getSigningCredentials()!;

        public Task<IReadOnlyCollection<SigningCredentials>> GetAllSigningCredentialsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<SigningCredentials>>([]);

        public Task<IReadOnlyCollection<SecurityKeyInfo>> GetValidationKeysAsync(
            CancellationToken cancellationToken = default) =>
            getValidationKeys();

        public Task<string> CreateJwtAsync(
            Token token,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class ThrowingClaimsIdentityDiagnosticsStore : IIdentityDiagnosticsStore
    {
        public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<string>> GetDistinctUserClaimTypesAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Claims query boom");

        public Task<IReadOnlyList<ReservedClaimHolder>> GetClaimHoldersAsync(
            IReadOnlyCollection<string> claimTypes,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}