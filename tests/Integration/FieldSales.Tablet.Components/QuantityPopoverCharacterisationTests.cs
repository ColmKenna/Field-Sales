using FieldSales.Pricing;
using FieldSales.Tablet.Components.Shared;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

public sealed partial class TabletSessionScreenTests
{
    [Fact]
    public async Task Should_UpdateThePromptBelowThePrice_When_TheRepTypes()
    {
        ProductSearchResult product = ColdFlu with { Price = 2.20m };
        LocationPrices prices = new(new DateOnly(2026, 10, 29), [],
            new Dictionary<Guid, IReadOnlyList<QuantityBreak>> { [product.Id] = [new(10m, 2m), new(30m, 1.80m)] });
        await using Screen screen = new(typeof(QuantityPopover));
        await screen.Open(new()
        {
            [nameof(QuantityPopover.Product)] = product,
            [nameof(QuantityPopover.Prices)] = prices
        });
        Assert.DoesNotContain("save €", screen.Renderer.Text(screen.Id));

        await screen.Type("popover-quantity", "9");
        string text = screen.Renderer.Text(screen.Id);
        int price = text.IndexOf("€2.20 · list price", StringComparison.Ordinal);
        int prompt = text.IndexOf("1 more for €2.00 each — save €2.00 on 10", StringComparison.Ordinal);
        Assert.True(price >= 0 && prompt > price);

        await screen.Type("popover-quantity", "10");
        Assert.Contains("€2.00 · Break: 10+", screen.Renderer.Text(screen.Id));
        Assert.Contains("20 more for €1.80 each — save €6.00 on 30", screen.Renderer.Text(screen.Id));

        await screen.Type("popover-quantity", "0");
        Assert.DoesNotContain("save €", screen.Renderer.Text(screen.Id));
        await screen.Type("popover-quantity", "");
        Assert.DoesNotContain("save €", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_ShowExistingQuoteAndValidation_When_PopoverQuantityChanges()
    {
        await using Screen screen = new(typeof(QuantityPopover));
        LocationPrices prices = new(new DateOnly(2026, 10, 29), [],
            new Dictionary<Guid, IReadOnlyList<QuantityBreak>> { [ColdFlu.Id] = [new(10m, 8m)] });
        await screen.Open(new()
        {
            [nameof(QuantityPopover.Product)] = ColdFlu,
            [nameof(QuantityPopover.Prices)] = prices
        });

        Assert.True(string.IsNullOrEmpty(screen.Renderer.Value(screen.Id, "popover-quantity")));
        Assert.Contains("€8.95 · list price", screen.Renderer.Text(screen.Id));
        Assert.NotNull(AddDisabled(screen));

        await screen.Type("popover-quantity", "10");
        Assert.Contains("€8.00 · Break: 10+", screen.Renderer.Text(screen.Id));
        Assert.Null(AddDisabled(screen));

        await screen.Type("popover-quantity", "0");
        Assert.Contains("€8.95 · list price", screen.Renderer.Text(screen.Id));
        Assert.Contains("Enter a quantity of 1 or more", screen.Renderer.Text(screen.Id));
        Assert.NotNull(AddDisabled(screen));
    }
}
