using FieldSales.Tests.Accessibility;

namespace FieldSales.Web.Tests;

/// <summary>The staff website's focus ring and control outlines (WCAG 2.2 SC 2.4.7, 1.4.11; technique C40).</summary>
[Trait("Category", "Unit")]
public sealed class FocusIndicatorTests
{
    private const string Path = "src/FieldSales.Web/wwwroot/css/site.css";
    private static readonly Stylesheet Site = Stylesheet.Load(Path);

    [Fact]
    public void Should_RingEveryFocusableControl_When_ItTakesKeyboardFocus()
    {
        Assert.StartsWith("3px solid", Site.Value(FocusRing.Everything, "outline"));
        Assert.Equal("0 0 0 2px " + Site.Token("--focus-halo"), Site.Value(FocusRing.Everything, "box-shadow"));
        Assert.Equal(1, FocusRing.Outlines(Path));
    }

    [Theory]
    [InlineData("#f5f7fa", "the page")]
    [InlineData("#ffffff", "a panel")]
    public void Should_ShowTheRingOnLightSurfaces_When_ItIsTwoColours(string surface, string where)
    {
        string ring = Site.LineColour(FocusRing.Everything, "outline");
        Assert.True(Contrast.Ratio(ring, Site.Token("--focus-halo")) >= FocusRing.TwoColourSeparation);
        Contrast.AtLeast(Contrast.NonText, ring, surface, "Ring on " + where);
    }

    [Fact]
    public void Should_ShowTheHaloOnAButton_When_TheButtonIsDark() =>
        Contrast.AtLeast(Contrast.NonText, Site.Token("--focus-halo"), Site.Value(".button", "background"), "Halo on a primary button");

    [Theory]
    [InlineData(".product-form input")]
    [InlineData(".attribute-form textarea")]
    [InlineData(".product-search-field select")]
    [InlineData(".location-assignment-options button")]
    [InlineData(".permission-change input")]
    public void Should_OutlineTheControlAtThreeToOne_When_ItSitsOnWhite(string selector) =>
        Contrast.AtLeast(Contrast.NonText, Site.LineColour(selector, "border"), "#ffffff", selector + " border");
}
