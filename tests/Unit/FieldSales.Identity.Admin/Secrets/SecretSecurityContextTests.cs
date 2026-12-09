using FieldSales.Identity.Services.Apis;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.SecretReveals;
using FieldSales.Identity.Services.Secrets;
using FieldSales.Identity.Services.Users;

namespace FieldSales.Identity.Admin.Tests.Secrets;

[Trait("Category", "Unit")]

public sealed class SecretSecurityContextTests
{
    [Fact]
    public void Create_WithValidParameters_InitializesCorrectly()
    {
        var context = SecretSecurityContext.Create(
            new UserId("user-123"),
            SecretRevealPurpose.ClientCreated,
            "  client-app  ");

        Assert.Equal(new UserId("user-123"), context.ActorSubjectId);
        Assert.Equal(SecretRevealPurpose.ClientCreated, context.Purpose);
        Assert.Equal("client-app", context.TargetId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithInvalidTargetId_ThrowsArgumentException(string? invalidTargetId)
    {
        Assert.Throws<ArgumentException>(() =>
            SecretSecurityContext.Create(
                new UserId("user-123"),
                SecretRevealPurpose.ClientCreated,
                invalidTargetId!));
    }

    [Fact]
    public void AddApiResourceSecretCommand_ToCreateSecretCommand_MapsProperties()
    {
        DateTime expiration = DateTime.UtcNow.AddDays(7);
        var apiSecretCmd = new AddApiResourceSecretCommand(ScopeName.Create("api-1"), "Api Secret", expiration);

        var unifiedCmd = apiSecretCmd.ToCreateSecretCommand();

        Assert.Equal("api-1", unifiedCmd.TargetId);
        Assert.Equal("Api Secret", unifiedCmd.Description);
        Assert.Equal(expiration, unifiedCmd.ExpirationUtc);
    }
}