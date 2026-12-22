using FieldSales.Tests.Accessibility;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WCAG 2.2 SC 1.4.10 (Reflow) checks against the tablet's stylesheet.</summary>
public sealed class TabletReflowTests
{
    private static readonly Stylesheet App = Stylesheet.Load("src/FieldSales.Tablet/wwwroot/app.css");

    [Theory]
    [InlineData(".product-pages")]
    [InlineData(".sent-website")]
    [InlineData(".saved-call-lines li")]
    public void Should_WrapFlexRows_When_TheViewportIsNarrow(string selector) =>
        Assert.Equal("wrap", App.Value(selector, "flex-wrap"));

    [Theory]
    [InlineData(".order-lines li > :not(button)")]
    [InlineData(".sent-website-reason")]
    [InlineData(".saved-call-lines li > *")]
    public void Should_AllowLongTextToWrapWithoutOverflow_When_InsideNarrowRows(string selector)
    {
        Assert.Equal("0", App.Value(selector, "min-width"));
        Assert.Equal("anywhere", App.Value(selector, "overflow-wrap"));
    }

    [Fact]
    public void Should_StackOrderLinesAndKeepLogicalOrder_When_Below480px()
    {
        Assert.Equal(["1fr auto auto auto", "minmax(0, 1fr)"], App.DeclaredAll(".order-lines li", "grid-template-columns"));
        Assert.Equal(["2", "auto"], App.DeclaredAll(".order-lines li span:nth-child(2)", "grid-row"));
        Assert.Equal(["1", "auto"], App.DeclaredAll(".order-lines li span:nth-child(2)", "grid-column"));
    }

    [Fact]
    public void Should_RemovePriceInfoLeftOffsetWhileKeepingTouchTarget_When_Below480px()
    {
        Assert.Equal(["8px", "0"], App.DeclaredAll(".price-info", "margin-left"));
        Assert.Equal("56px", App.Value(".price-info", "min-width"));
        Assert.Equal("56px", App.Value(".price-info", "min-height"));
    }
}
