using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Validation;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Clients;

[Trait("Category", "Unit")]
public sealed class ClientAuthenticationValidationTests
{
    private static ClientAuthenticationService CreateService()
    {
        var auditWriter = new Mock<IAuditWriter>();
        var validator = new Mock<IClientConfigurationValidator>();
        return new ClientAuthenticationService(null!, auditWriter.Object, validator.Object);
    }

    [Fact]
    public async Task GetClientAuthentication_EmptyIdNeedsNoLookup()
    {
        var service = CreateService();
        Assert.Null(await service.GetClientAuthenticationAsync(ClientId.Empty));
    }

    [Fact]
    public async Task UpdateClientAuthenticationAsync_ValidListsWithEmptyClientId_RecordsOnlyClientIdError()
    {
        var service = CreateService();
        var input = new ClientAuthenticationInputModel
        {
            GrantTypes = [" authorization_code ", "authorization_code", " "],
            RedirectUris = [" https://example.com/cb ", "https://example.com/cb", ""],
            PostLogoutRedirectUris = [" https://example.com/out ", ""],
            CorsOrigins = [" https://example.com:443/ ", "https://EXAMPLE.com", " "],
            FrontChannelLogoutUri = "https://example.com/front",
            BackChannelLogoutUri = "https://example.com/back"
        };

        var result = await service.UpdateClientAuthenticationAsync(ClientId.Empty, input);

        Assert.False(result.Succeeded);
        Assert.Equal(["Id"], result.Errors.Keys.ToArray());
    }

    [Fact]
    public async Task UpdateClientAuthenticationAsync_NullAndInvalidLists_RecordsAllValidationErrors()
    {
        var service = CreateService();
        var input = new ClientAuthenticationInputModel
        {
            GrantTypes = null!,
            RedirectUris = null!,
            PostLogoutRedirectUris = null!,
            CorsOrigins = null!,
            FrontChannelLogoutUri = " ",
            BackChannelLogoutUri = null
        };

        var nullResult = await service.UpdateClientAuthenticationAsync(ClientId.Create("client-1"), input);

        Assert.False(nullResult.Succeeded);
        Assert.Contains("Input.GrantTypes", nullResult.Errors.Keys);

        var invalidInput = new ClientAuthenticationInputModel
        {
            GrantTypes = [new string('g', ValidationConstants.MaxGrantTypeLength + 1)],
            RedirectUris = ["ftp://bad.example.com"],
            PostLogoutRedirectUris = ["not-a-uri"],
            CorsOrigins = ["https://example.com/path-not-allowed"],
            FrontChannelLogoutUri = "ftp://bad.example.com/front",
            BackChannelLogoutUri = "ftp://bad.example.com/back"
        };

        var invalidResult = await service.UpdateClientAuthenticationAsync(ClientId.Create("client-1"), invalidInput);

        Assert.False(invalidResult.Succeeded);
        Assert.Contains("Input.GrantTypes", invalidResult.Errors.Keys);
        Assert.Contains("Input.RedirectUris", invalidResult.Errors.Keys);
        Assert.Contains("Input.PostLogoutRedirectUris", invalidResult.Errors.Keys);
        Assert.Contains("Input.CorsOrigins", invalidResult.Errors.Keys);
        Assert.Contains("Input.FrontChannelLogoutUri", invalidResult.Errors.Keys);
        Assert.Contains("Input.BackChannelLogoutUri", invalidResult.Errors.Keys);
    }

    [Fact]
    public async Task UpdateClientBasicsAsync_InvalidInputs_RecordsExpectedValidationErrors()
    {
        var service = new ClientOverviewService(null!, Mock.Of<IAuditWriter>(),
            Mock.Of<IClientConfigurationValidator>(), TimeProvider.System);

        var emptyResult = await service.UpdateClientBasicsAsync(ClientId.Empty, " ", " ");
        Assert.False(emptyResult.Succeeded);
        Assert.Contains("Id", emptyResult.Errors.Keys);
        Assert.Contains("Input.ClientName", emptyResult.Errors.Keys);
        Assert.DoesNotContain("Input.Description", emptyResult.Errors.Keys);

        var overlongResult = await service.UpdateClientBasicsAsync(
            ClientId.Create("client-1"),
            new string('n', ValidationConstants.MaxNameLength + 1),
            new string('d', ValidationConstants.MaxDescriptionLength + 1));
        Assert.False(overlongResult.Succeeded);
        Assert.Contains("Input.ClientName", overlongResult.Errors.Keys);
        Assert.Contains("Input.Description", overlongResult.Errors.Keys);

        var validFieldsEmptyId = await service.UpdateClientBasicsAsync(ClientId.Empty, "Valid Client", "Valid description");
        Assert.False(validFieldsEmptyId.Succeeded);
        Assert.Equal(["Id"], validFieldsEmptyId.Errors.Keys.ToArray());
    }
}
