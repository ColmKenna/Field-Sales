using FieldSales.Tests.Accessibility;

namespace FieldSales.Identity.Admin.Tests.Shared;

/// <summary>WCAG 2.2 AA SC 1.4.10 Reflow checks on the Identity admin console stylesheet so filter bars,
/// secret reveal controls, danger rows, and header breadcrumbs wrap cleanly at 320 CSS px without clipping.</summary>
[Trait("Category", "Unit")]
public class ConsoleReflowTests
{
    private const string Css = "src/FieldSales.Identity/src/FieldSales.Identity/wwwroot/css/";
    private static readonly Stylesheet Admin = Stylesheet.Load(Css + "shared.css", Css + "admin.css");

    [Theory]
    [InlineData(".list-filter")]
    [InlineData(".filter-actions")]
    [InlineData(".secret-reveal-controls")]
    [InlineData(".alert-success-row")]
    [InlineData(".danger-row")]
    [InlineData(".crumbs")]
    public void Should_WrapFlexRows_When_ViewportIsNarrow(string selector) =>
        Assert.Equal("wrap", Admin.Value(selector, "flex-wrap"));

    [Fact]
    public void Should_UseFluidMinimumTrackWidth_When_RenderingFilterGrid()
    {
        Assert.Equal("repeat(auto-fit, minmax(min(180px, 100%), 1fr))", Admin.Value(".filter-grid", "grid-template-columns"));
        Assert.Equal("0", Admin.Value(".filter-grid", "min-width"));
    }

    [Theory]
    [InlineData(".list-filter > .form-control")]
    [InlineData(".secret-reveal-value")]
    [InlineData(".alert-success-row code")]
    [InlineData(".danger-row > div")]
    [InlineData(".crumbs")]
    public void Should_AllowFlexChildrenToShrink_When_ViewportIsNarrow(string selector) =>
        Assert.Equal("0", Admin.Value(selector, "min-width"));

    [Fact]
    public void Should_KeepHeaderControlsUnshrunkAndPanelsNonClipping_When_ContentReflows()
    {
        Assert.Equal("0", Admin.Value(".burger", "flex-shrink"));
        Assert.Equal("0", Admin.Value(".user-menu", "flex-shrink"));
        Assert.Null(Admin.Find(".panel", "overflow"));
    }
}
