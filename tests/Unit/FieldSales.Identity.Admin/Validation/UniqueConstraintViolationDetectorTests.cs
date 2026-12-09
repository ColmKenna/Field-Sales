using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Admin.Tests.Validation;

[Trait("Category", "Unit")]
public sealed class UniqueConstraintViolationDetectorTests
{
    [Theory]
    [InlineData("SQLite Error 19: 'UNIQUE constraint failed: ApiScopes.Name'.")]
    [InlineData("sqlite error 19: 'unique constraint failed: Clients.ClientId'.")]
    public void Should_ReturnTrue_When_InnerExceptionMessageContainsSqliteUniqueConstraintFailed(string innerMessage)
    {
        DbUpdateException exception = new("Save failed", new InvalidOperationException(innerMessage));

        bool isUniqueViolation = UniqueConstraintViolationDetector.IsUniqueConstraintViolation(exception);

        Assert.True(isUniqueViolation);
    }

    [Fact]
    public void Should_ReturnTrue_When_OuterExceptionMessageContainsSqliteUniqueConstraintFailedAndInnerIsNull()
    {
        DbUpdateException exception = new("UNIQUE constraint failed: AspNetRoles.NormalizedName");

        bool isUniqueViolation = UniqueConstraintViolationDetector.IsUniqueConstraintViolation(exception);

        Assert.True(isUniqueViolation);
    }

    [Fact]
    public void Should_ReturnFalse_When_DbUpdateExceptionIsUnrelated()
    {
        DbUpdateException exception = new("Save failed", new InvalidOperationException("Database connection was closed."));

        bool isUniqueViolation = UniqueConstraintViolationDetector.IsUniqueConstraintViolation(exception);

        Assert.False(isUniqueViolation);
    }
}
