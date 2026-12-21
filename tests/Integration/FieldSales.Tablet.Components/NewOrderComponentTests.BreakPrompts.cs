using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

public sealed partial class NewOrderComponentTests
{
    [Fact]
    public async Task Should_ShowTheNextBreakAndNewPrice_When_AnEditableLineCrossesABreak()
    {
        ProductSearchResult product = ColdFlu with { Price = 2.20m };
        OrderLine line = LineFor(product, 8m);
        LocationPrices prices = new(new DateOnly(2026, 10, 29), [],
            new Dictionary<Guid, IReadOnlyList<QuantityBreak>> { [product.Id] = [new(10m, 2m), new(30m, 1.80m)] });
        SavedOrder saved = new(OrderState.InProgress, line);
        await using Screen screen = Open(new(), index: new ProductSearchIndex("generation", [product]));
        screen.Tablet.ReadPrices = (_, _) => prices;
        screen.Tablet.FindView = (_, _) => new(saved.Order, OrderStanding.InProgress, null);
        screen.Tablet.ChangeLine = (_, _, _, quantity) => new(saved.Order with
        {
            Lines = [line with { Quantity = quantity, Price = new(2m, PriceKinds.Break, "Break: 10+", []) }]
        }, null);
        await screen.ShowOrder(saved.Order.Id);
        await screen.Until(() => LineTextOrNull(screen, product.Name) is not null);
        Assert.Contains("2 more for €2.00 each — save €2.00 on 10", LineText(screen, product.Name));

        await screen.ClickLabelled($"Change {product.Name}");
        await screen.Type("edit-quantity", "10");
        string preview = LineText(screen, product.Name);
        Assert.Contains("At this quantity: €2.00 · Break: 10+", preview);
        Assert.Contains("20 more for €1.80 each — save €6.00 on 30", preview);
        Assert.DoesNotContain("2 more for €2.00 each", preview);
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p class=\"quantity-quote\">At this quantity: €2.00 · Break: 10+</p><p class=\"break-prompt\">20 more for €1.80 each — save €6.00 on 30</p></div>",
            screen.Renderer.Markup(screen.Id));

        await screen.Click("Save");
        await screen.Until(() => !screen.Renderer.AttributeValues(screen.Id, "id").Contains("edit-quantity"));
        Assert.Contains("€2.00 — Break: 10+", LineText(screen, product.Name));
        Assert.Contains("20 more for €1.80 each — save €6.00 on 30", LineText(screen, product.Name));
    }

    [Fact]
    public async Task Should_HideThePrompt_When_TheSavedSourceIsNoLongerTheWinner()
    {
        OrderLine line = LineFor(ColdFlu, 8m);
        PriceListTier tier = new("Tier B", new Dictionary<Guid, decimal> { [ColdFlu.Id] = line.Price.Amount });
        LocationPrices prices = new(new DateOnly(2026, 10, 29), [tier],
            new Dictionary<Guid, IReadOnlyList<QuantityBreak>> { [ColdFlu.Id] = [new(10m, 2m)] });
        SavedOrder saved = new(OrderState.InProgress, line);
        await using Screen screen = Open(new(), index: new ProductSearchIndex("generation", [ColdFlu]));
        screen.Tablet.ReadPrices = (_, _) => prices;
        screen.Tablet.FindView = (_, _) => new(saved.Order, OrderStanding.InProgress, null);
        await screen.ShowOrder(saved.Order.Id);
        await screen.Until(() => LineTextOrNull(screen, ColdFlu.Name) is not null);

        Assert.Contains("€3.00 — list price", LineText(screen, ColdFlu.Name));
        Assert.DoesNotContain("save €", LineText(screen, ColdFlu.Name));
        await screen.ClickLabelled($"Change {ColdFlu.Name}");
        await screen.Type("edit-quantity", "10");
        Assert.DoesNotContain("At this quantity:", LineText(screen, ColdFlu.Name));
        Assert.DoesNotContain("save €", LineText(screen, ColdFlu.Name));
    }
}
