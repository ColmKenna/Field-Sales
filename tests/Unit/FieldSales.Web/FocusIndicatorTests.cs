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
    [InlineData("#eefaf2", "a status banner")]
    [InlineData("#fff2f0", "an alert banner")]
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
    [InlineData(".area-choices a")]
    [InlineData(".product-form input")]
    [InlineData(".attribute-form textarea")]
    [InlineData(".product-search-field select")]
    [InlineData(".location-assignment-options button")]
    [InlineData(".permission-change input")]
    [InlineData(".availability-state")]
    [InlineData(".order-filters input")]
    [InlineData(".order-filters select")]
    [InlineData(".order-decisions input")]
    [InlineData(".order-decisions textarea")]
    [InlineData(".reference-add input:not([type=\"hidden\"])")]
    [InlineData(".reference-add textarea")]
    [InlineData(".reference-filter select")]
    [InlineData(".permission-cohort-action textarea")]
    public void Should_OutlineTheControlAtThreeToOne_When_ItSitsOnWhite(string selector)
    {
        string border = Site.LineColour(selector, "border");
        Contrast.AtLeast(Contrast.NonText, border, "#ffffff", selector + " border on white");
        Contrast.AtLeast(Contrast.NonText, border, "#f5f7fa", selector + " border on page");
    }
}
