using FieldSales.Pricing;
using FieldSales.Tablet.Components.Shared;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>The shared Blazor error-attribute helper (<see cref="FieldProblem"/>) and its wiring on
/// <see cref="QuantityPopover"/> when a submit error is shown (WCAG 2.2 SC 3.3.1, 4.1.2).</summary>
public sealed partial class TabletSessionScreenTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_ReturnNoAttributes_When_ProblemIsEmptyOrWhitespace(string? problem)
    {
        Assert.Empty(FieldProblem.For("qty", problem));
        Assert.Empty(FieldProblem.For("qty", problem, problem));
    }

    [Fact]
    public void Should_ReturnInvalidAndDescribedBy_When_ProblemOrErrorIsPresent()
    {
        IReadOnlyDictionary<string, object> onlyProblem = FieldProblem.For("qty", "Too low", null);
        Assert.Equal("true", onlyProblem["aria-invalid"]);
        Assert.Equal("qty-problem", onlyProblem["aria-describedby"]);

        IReadOnlyDictionary<string, object> onlyError = FieldProblem.For("qty", null, "Could not save");
        Assert.Equal("true", onlyError["aria-invalid"]);
        Assert.Equal("qty-error", onlyError["aria-describedby"]);

        IReadOnlyDictionary<string, object> both = FieldProblem.For("qty", "Too low", "Could not save");
        Assert.Equal("true", both["aria-invalid"]);
        Assert.Equal("qty-problem qty-error", both["aria-describedby"]);
    }

    [Fact]
    public async Task Should_LinkPopoverQuantityToErrorAndProblem_When_EitherOrBothAreShown()
    {
        LocationPrices prices = new(new DateOnly(2026, 10, 29), [], new Dictionary<Guid, IReadOnlyList<QuantityBreak>>());

        await using Screen screen = new(typeof(QuantityPopover));
        await screen.Open(new()
        {
            [nameof(QuantityPopover.Product)] = ColdFlu,
            [nameof(QuantityPopover.Prices)] = prices,
            [nameof(QuantityPopover.Error)] = "Could not add to order."
        });

        string withError = screen.Renderer.Markup(screen.Id);
        Assert.Matches("<input id=\"popover-quantity\"[^>]*aria-invalid=\"true\" aria-describedby=\"popover-quantity-error\"", withError);
        Assert.Contains("id=\"popover-quantity-error\"", withError);

        await screen.Type("popover-quantity", "0");
        string withBoth = screen.Renderer.Markup(screen.Id);
        Assert.Matches("<input id=\"popover-quantity\"[^>]*aria-invalid=\"true\" aria-describedby=\"popover-quantity-problem popover-quantity-error\"", withBoth);
        Assert.Contains("id=\"popover-quantity-problem\"", withBoth);
        Assert.Contains("id=\"popover-quantity-error\"", withBoth);
    }
}
