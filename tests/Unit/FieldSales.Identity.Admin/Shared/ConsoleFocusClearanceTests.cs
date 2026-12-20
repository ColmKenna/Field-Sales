using FieldSales.Tests.Accessibility;

namespace FieldSales.Identity.Admin.Tests.Shared;

/// <summary>The console's skip link (WCAG 2.2 SC 2.4.1) and the room kept under its fixed header so a focused control is
/// never hidden behind it (SC 2.4.11).</summary>
[Trait("Category", "Unit")]
public class ConsoleFocusClearanceTests
{
    private const string Css = "src/FieldSales.Identity/src/FieldSales.Identity/wwwroot/css/";
    private static readonly Stylesheet Admin = Stylesheet.Load(Css + "shared.css", Css + "admin.css");

    [Fact]
    public void Should_StopScrollingBelowTheFixedHeader_When_FocusMovesToAControl()
    {
        Assert.Equal("fixed", Admin.Value(".header", "position"));
        Assert.Equal("var(--header-h)", Admin.Declared(".header", "height"));
        Assert.Equal("calc(var(--header-h) + 16px)", Admin.Declared("html", "scroll-padding-top"));
    }

    [Fact]
    public void Should_ShowTheSkipLinkAboveTheSidebarOnlyWhileFocused_When_ItIsReadable()
    {
        Assert.StartsWith("-", Admin.Value(".skip-link", "top"));
        Assert.Equal("8px", Admin.Value(".skip-link:focus", "top"));
        Assert.Equal("calc(var(--z-tooltip) + 1)", Admin.Declared(".skip-link", "z-index"));
        Contrast.AtLeast(Contrast.Text, Admin.Value(".skip-link", "color"), Admin.Value(".skip-link", "background"), "Skip link");
    }
}
