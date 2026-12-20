using FieldSales.Tests.Accessibility;

namespace FieldSales.Web.Tests;

/// <summary>The staff website's skip link (WCAG 2.2 SC 2.4.1): the first Tab stop on every page, hidden until focused, and
/// sending focus to the main content.</summary>
[Trait("Category", "Unit")]
public sealed class SkipLinkTests
{
    private static readonly Stylesheet Site = Stylesheet.Load("src/FieldSales.Web/wwwroot/css/site.css");
    private static readonly string Layout = File.ReadAllText(
        Path.Combine(Stylesheet.RepositoryRoot(), "src", "FieldSales.Web", "Pages", "Shared", "_Layout.cshtml"));

    [Fact]
    public void Should_SkipToTheMainContent_When_TheFirstTabStopIsFollowed()
    {
        int body = Layout.IndexOf("<body>", StringComparison.Ordinal);
        int skip = Layout.IndexOf("<a class=\"skip-link\" href=\"#main\">Skip to main content</a>", StringComparison.Ordinal);
        Assert.True(skip > body, "The skip link is in the body");
        Assert.True(skip < Layout.IndexOf("<header>", StringComparison.Ordinal), "The skip link comes before the navigation");
        Assert.Contains("<main id=\"main\" role=\"main\" tabindex=\"-1\">", Layout);
    }

    [Fact]
    public void Should_ShowTheSkipLinkOnlyWhileFocused_When_ItIsReadable()
    {
        Assert.StartsWith("-", Site.Value(".skip-link", "top"));
        Assert.Equal("8px", Site.Value(".skip-link:focus", "top"));
        Contrast.AtLeast(Contrast.Text, Site.Value(".skip-link", "color"), Site.Value(".skip-link", "background"), "Skip link");
    }
}
