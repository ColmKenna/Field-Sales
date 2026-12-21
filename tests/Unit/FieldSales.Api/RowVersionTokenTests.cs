using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class RowVersionTokenTests
{
    private static readonly byte[] ValidBytes = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly string ValidToken = Convert.ToBase64String(ValidBytes);

    [Fact]
    public void Should_ReturnEightBytes_When_TryParseReceivesValidBase64()
    {
        bool parsed = RowVersionToken.TryParse(ValidToken, out byte[]? version);

        Assert.True(parsed);
        Assert.Equal(ValidBytes, version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64!")]
    [InlineData("AQID")]
    [InlineData("AQIDBAUGBw==")]
    [InlineData("AQIDBAUGBwgJ")]
    public void Should_ReturnFalseAndNull_When_TryParseReceivesInvalidOrWrongLengthValue(string? value)
    {
        bool parsed = RowVersionToken.TryParse(value, out byte[]? version);

        Assert.False(parsed);
        Assert.Null(version);
    }

    [Fact]
    public void Should_ReturnEightBytes_When_ParseReceivesValidBase64()
    {
        byte[] version = RowVersionToken.Parse(ValidToken, () => new InvalidOperationException("Reload."));

        Assert.Equal(ValidBytes, version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64!")]
    [InlineData("AQID")]
    [InlineData("AQIDBAUGBw==")]
    [InlineData("AQIDBAUGBwgJ")]
    public void Should_ThrowCallerValidationException_When_ParseReceivesInvalidOrWrongLengthValue(string? value)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            RowVersionToken.Parse(value, () => new InvalidOperationException("Reload before saving.")));

        Assert.Equal("Reload before saving.", error.Message);
    }

    [Fact]
    public void Should_ReturnParsedBytes_When_EnsureMatchReceivesMatchingVersion()
    {
        byte[] version = RowVersionToken.EnsureMatch(ValidBytes, ValidToken, () => new InvalidOperationException("Reload."));

        Assert.Equal(ValidBytes, version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AQID")]
    [InlineData("AQIDBAUGBwgJ")]
    public void Should_ThrowCallerValidationException_When_EnsureMatchReceivesInvalidVersion(string? value)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            RowVersionToken.EnsureMatch(ValidBytes, value, () => new InvalidOperationException("Reload before saving.")));

        Assert.Equal("Reload before saving.", error.Message);
    }

    [Fact]
    public void Should_ThrowDbUpdateConcurrencyException_When_EnsureMatchDetectsVersionMismatch()
    {
        string differentToken = Convert.ToBase64String([8, 7, 6, 5, 4, 3, 2, 1]);

        Assert.Throws<DbUpdateConcurrencyException>(() =>
            RowVersionToken.EnsureMatch(ValidBytes, differentToken, () => new InvalidOperationException("Reload.")));
    }
}
