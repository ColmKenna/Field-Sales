using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Validation;

namespace FieldSales.Identity.Admin.Tests.Clients;

[Trait("Category", "Unit")]
public sealed class ClientInputNormalizerTests
{
    [Fact]
    public void TrimmedDistinct_NullOrEmpty_ReturnsEmptyList()
    {
        Assert.Empty(ClientInputNormalizer.TrimmedDistinct(null));
        Assert.Empty(ClientInputNormalizer.TrimmedDistinct([]));
        Assert.Empty(ClientInputNormalizer.TrimmedDistinct(["", "   ", "\t"]));
    }

    [Fact]
    public void TrimmedDistinct_TrimsAndDeduplicatesUsingOrdinalComparison()
    {
        List<string> result = ClientInputNormalizer.TrimmedDistinct([
            " https://example.com/a ",
            "https://example.com/a",
            " ",
            "https://Example.com/a",
            "\thttps://example.com/b\n"
        ]);

        Assert.Equal(["https://example.com/a", "https://Example.com/a", "https://example.com/b"], result);
    }

    [Fact]
    public void FirstInvalidHttpOrHttpsUri_AllValid_ReturnsNull()
    {
        string? invalid = ClientInputNormalizer.FirstInvalidHttpOrHttpsUri(
            ["https://example.com/callback", "http://localhost:5000/signin"],
            ValidationConstants.MaxClientRedirectUriLength);

        Assert.Null(invalid);
    }

    [Fact]
    public void FirstInvalidHttpOrHttpsUri_ReturnsFirstInvalidOrOverlongUri()
    {
        string overlong = "https://example.com/" + new string('a', ValidationConstants.MaxClientRedirectUriLength);
        string? invalid = ClientInputNormalizer.FirstInvalidHttpOrHttpsUri(
            ["https://example.com/ok", "ftp://bad.example.com", overlong],
            ValidationConstants.MaxClientRedirectUriLength);

        Assert.Equal("ftp://bad.example.com", invalid);

        string? invalidOverlong = ClientInputNormalizer.FirstInvalidHttpOrHttpsUri(
            ["https://example.com/ok", overlong],
            ValidationConstants.MaxClientRedirectUriLength);

        Assert.Equal(overlong, invalidOverlong);
    }

    [Fact]
    public void TryNormalizeCorsOrigins_NullOrWhitespace_SucceedsWithEmptyList()
    {
        bool okNull = ClientInputNormalizer.TryNormalizeCorsOrigins(null, out List<string> nullOrigins, out string? nullInvalid);
        Assert.True(okNull);
        Assert.Empty(nullOrigins);
        Assert.Null(nullInvalid);

        bool okBlank = ClientInputNormalizer.TryNormalizeCorsOrigins(["", "   "], out List<string> blankOrigins, out string? blankInvalid);
        Assert.True(okBlank);
        Assert.Empty(blankOrigins);
        Assert.Null(blankInvalid);
    }

    [Fact]
    public void TryNormalizeCorsOrigins_ValidOrigins_NormalizesAndDeduplicatesIgnoringCase()
    {
        bool ok = ClientInputNormalizer.TryNormalizeCorsOrigins(
            [" https://Example.com:443/ ", "https://example.com", "http://localhost:3000/", "HTTP://LOCALHOST:3000"],
            out List<string> origins,
            out string? invalidOrigin);

        Assert.True(ok);
        Assert.Null(invalidOrigin);
        Assert.Equal(["https://example.com", "http://localhost:3000"], origins);
    }

    [Fact]
    public void TryNormalizeCorsOrigins_InvalidOrigin_StopsAndReturnsTrimmedInvalidOrigin()
    {
        bool ok = ClientInputNormalizer.TryNormalizeCorsOrigins(
            ["https://valid.example.com", "  https://bad.example.com/path  ", "ftp://also-bad.example.com"],
            out List<string> origins,
            out string? invalidOrigin);

        Assert.False(ok);
        Assert.Equal("https://bad.example.com/path", invalidOrigin);
        Assert.Equal(["https://valid.example.com"], origins);
    }
}
