using FieldSales.Identity.Services.Apis;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Apis;

[Trait("Category", "Unit")]
public sealed class ScopeCreationValidationTests
{
    private readonly ApiResourceEditorService service = new(null!, Mock.Of<IAuditWriter>());

    [Theory]
    [InlineData(" ", "Scope name is required.")]
    [InlineData("two words", "Scope name contains invalid characters.")]
    public async Task CreateScope_ReportsResourceAndScopeErrorsTogether(string scope, string message)
    {
        var result = await service.CreateScopeAsync(new(ScopeName.Empty, scope, null));

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal("API Resource name is required.", Assert.Single(result.Errors["Name"]));
        Assert.Equal(message, Assert.Single(result.Errors["CreateScope.ScopeName"]));
    }

    [Fact]
    public async Task CreateScope_DefaultResourceAndNullScope_ReportsBothRequiredFields()
    {
        var result = await service.CreateScopeAsync(new(default, null!, null));

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal("API Resource name is required.", Assert.Single(result.Errors["Name"]));
        Assert.Equal("Scope name is required.", Assert.Single(result.Errors["CreateScope.ScopeName"]));
    }

    [Fact]
    public async Task CreateScope_ReportsBothLengthLimits()
    {
        string scope = new('s', ValidationConstants.MaxScopeNameLength + 1);
        string display = new('d', ValidationConstants.MaxDisplayNameLength + 1);

        var result = await service.CreateScopeAsync(new(ScopeName.Create("sales"), scope, display));

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.StartsWith("Scope name cannot exceed", Assert.Single(result.Errors["CreateScope.ScopeName"]));
        Assert.StartsWith("Display name cannot exceed", Assert.Single(result.Errors["CreateScope.DisplayName"]));
    }
}
