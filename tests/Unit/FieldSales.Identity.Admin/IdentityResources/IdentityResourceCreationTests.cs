using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.IdentityResources;
using FieldSales.Identity.Services.Validation;
using Moq;

namespace FieldSales.Identity.Admin.Tests.IdentityResources;

[Trait("Category", "Unit")]
public sealed class IdentityResourceCreationTests
{
    [Theory]
    [InlineData(" ", AdminMutationStatus.ValidationFailed, "Resource name is required.")]
    [InlineData("two words", AdminMutationStatus.ValidationFailed, "Resource name contains invalid characters. Spaces are not allowed.")]
    [InlineData("openid", AdminMutationStatus.Denied, "'openid' is a protected identity resource name and cannot be created here.")]
    public async Task Create_InvalidOrProtectedName_RejectsBeforeLookup(string name, AdminMutationStatus status, string message)
    {
        var service = new IdentityResourceEditorService(null!, Mock.Of<IAuditWriter>());

        var result = await service.CreateAsync(name, null, null, true, false, false, true, []);

        Assert.Equal(status, result.Status);
        Assert.Equal(message, Assert.Single(result.Errors[string.Empty]));
    }
}
