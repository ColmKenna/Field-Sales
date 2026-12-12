using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Validation;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Clients;

[Trait("Category", "Unit")]
public sealed class ClientTokenSettingsValidationTests
{
    private readonly ClientDetailsService service = new(null!, Mock.Of<IAuditWriter>(),
        Mock.Of<IClientConfigurationValidator>(), TimeProvider.System);

    [Fact]
    public async Task GetClientAuthentication_EmptyIdNeedsNoLookup()
    {
        Assert.Null(await service.GetClientAuthenticationAsync(ClientId.Empty));
    }

    [Fact]
    public async Task UpdateTokenSettings_MissingClientAndInputReportsBothErrors()
    {
        var result = await service.UpdateClientTokenSettingsAsync(default, null!);

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal("Client ID is required.", Assert.Single(result.Errors["Id"]));
        Assert.Equal("Token settings are required.", Assert.Single(result.Errors["Input"]));
    }

    [Fact]
    public async Task UpdateTokenSettings_SlidingLifetimeCannotExceedAbsoluteLifetime()
    {
        ClientTokenSettingsInputModel input = new()
        {
            AccessTokenLifetime = TokenLifetime.FromMinutes(5),
            IdentityTokenLifetime = TokenLifetime.FromMinutes(5),
            AllowOfflineAccess = true,
            RefreshToken = new()
            {
                AbsoluteLifetime = TokenLifetime.FromDays(1),
                SlidingLifetime = TokenLifetime.FromDays(2)
            }
        };

        var result = await service.UpdateClientTokenSettingsAsync(ClientId.Create("sales"), input);

        Assert.Equal("Input.SlidingRefreshTokenLifetime", Assert.Single(result.Errors).Key);
        Assert.Contains("cannot exceed", result.ErrorMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateTokenSettings_RefreshLimitsOnlyApplyToOfflineAccess(bool offline)
    {
        ClientTokenSettingsInputModel input = new()
        {
            AllowOfflineAccess = offline,
            RefreshToken = new() { AbsoluteLifetime = default, SlidingLifetime = default }
        };

        var result = await service.UpdateClientTokenSettingsAsync(ClientId.Create("sales"), input);

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Contains("Input.AccessTokenLifetime", result.Errors.Keys);
        Assert.Contains("Input.IdentityTokenLifetime", result.Errors.Keys);
        Assert.Equal(offline, result.Errors.ContainsKey("Input.AbsoluteRefreshTokenLifetime"));
        Assert.Equal(offline, result.Errors.ContainsKey("Input.SlidingRefreshTokenLifetime"));
    }
}
