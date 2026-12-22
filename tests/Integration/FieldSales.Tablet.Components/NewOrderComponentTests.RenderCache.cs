using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

public sealed partial class NewOrderComponentTests
{
    [Fact]
    public async Task Should_UpdateCachedQuantitiesBreakPromptsAndLowCounts_When_OrderAndDraftChange()
    {
        Guid categoryId = Guid.Parse("77000000-0000-0000-0000-000000000010");
        ProductSearchResult product = ColdFlu with { Price = 2.20m, CategoryId = categoryId, Breadcrumb = "Remedies" };
        ProductSearchResult second = new(Guid.Parse("66000000-0000-0000-0000-000000000011"), "LOZ-36", "Throat Lozenges", "Remedies", "Each", 3.00m, categoryId);
        ProductSearchResult third = new(Guid.Parse("66000000-0000-0000-0000-000000000012"), "PLAS-20", "Plasters", "Remedies", "Each", 1.50m, categoryId);
        ProductSearchIndex index = new("cache-gen", [product, second, third], [new PadCategory(categoryId, null, "Remedies")]);
        LocationPrices prices = new(new DateOnly(2026, 10, 29), [],
            new Dictionary<Guid, IReadOnlyList<QuantityBreak>>
            {
                [product.Id] = [new(10m, 2.00m), new(30m, 1.80m)],
                [third.Id] = [new(5m, 1.20m)]
            });

        // Two lines for the same product verify OnOrder sums quantities across duplicate product lines.
        OrderLine firstLine = LineFor(product, 4m);
        OrderLine duplicateLine = LineFor(product, 4m);
        OrderLine secondLine = LineFor(second, 2m);
        Guid callId = Guid.NewGuid();
        TabletOrder currentOrder = new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.InProgress,
            ShopId, ShopId, "colm", new DateOnly(2026, 10, 29), callId, Snapshot, [firstLine, duplicateLine, secondLine]);

        await using Screen screen = Open(new(), index: index);
        screen.Tablet.ReadPrices = (_, _) => prices;
        screen.Tablet.FindView = (_, _) => new(currentOrder, OrderStanding.InProgress, null);
        screen.Tablet.AddWork = (_, _, _, productId, quantity) =>
        {
            ProductSearchResult added = index.Find(productId)!;
            currentOrder = currentOrder with { Lines = [.. currentOrder.Lines, LineFor(added, quantity)] };
            return new(currentOrder, null);
        };
        screen.Tablet.ChangeLine = (_, _, lineId, quantity) =>
        {
            currentOrder = currentOrder with
            {
                Lines = [.. currentOrder.Lines.Select(line => line.Id == lineId
                    ? line with { Quantity = quantity, Price = quantity >= 10m ? new(2.00m, PriceKinds.Break, "Break: 10+", []) : line.Price }
                    : line)]
            };
            return new(currentOrder, null);
        };
        screen.Tablet.RemoveLine = (_, _, lineId, _) =>
        {
            currentOrder = currentOrder with { Lines = [.. currentOrder.Lines.Where(line => line.Id != lineId)] };
            return new(currentOrder, null);
        };

        // Call draft starts with both products marked Low; both are on the order, so Low (0).
        CallDraft initialDraft = new(callId, CallChannel.InPerson, "", false,
        [
            new StockLine(product, SuggestionSources.LastVisit, "1", Low: true),
            new StockLine(second, SuggestionSources.LastVisit, "1", Low: true)
        ]);
        screen.Tablet.CallDrafts.Keep("colm", 0, ShopId, initialDraft);

        await screen.ShowOrder(currentOrder.Id);
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("3 lines"));

        // Expand pad and check summed OnOrder quantity (4 + 4 = 8) and cached Low (0).
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.ClickContaining(screen.Id, "Remedies"));
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("8 on order"));
        Assert.Contains("8 on order", screen.Renderer.Text(screen.Id));
        Assert.Contains("2 on order", screen.Renderer.Text(screen.Id));
        Assert.Contains("Low (0)", screen.Renderer.Text(screen.Id));
        Assert.Contains("6 more for €2.00 each — save €2.00 on 10", screen.Renderer.Text(screen.Id));

        // Unrelated search keystrokes and clearing keep cached values intact.
        await screen.Type("product-search", "Throat");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("1 matching product"));
        Assert.Contains("6 more for €2.00 each — save €2.00 on 10", screen.Renderer.Text(screen.Id));
        await screen.Type("product-search", "");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("8 on order"));

        // Edit the first line from 4 to 10: OnOrder becomes 14 and break prompt updates to the 30-unit break.
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.Click(screen.Id, "Change", occurrence: 0));
        await screen.Type("edit-quantity", "10");
        await screen.Click("Save");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("14 on order"));
        Assert.Contains("20 more for €1.80 each — save €6.00 on 30", screen.Renderer.Text(screen.Id));

        // Remove the second product line: OnOrder disappears for it and TookOff updates the draft (Low stays 0 as REMOVED).
        await screen.ClickLabelled($"Remove {second.Name}");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("2 lines"));
        Assert.DoesNotContain("2 on order", screen.Renderer.Text(screen.Id));
        Assert.Contains("Low (0)", screen.Renderer.Text(screen.Id));

        // External draft change (e.g. a new Low item added to the draft) invalidates the memoized LowList.
        CallDraft updatedDraft = screen.Tablet.CallDrafts.ReadCall("colm", 0, ShopId, callId)! with
        {
            Stock = [.. initialDraft.Lines, new StockLine(third, SuggestionSources.LastVisit, "0", Low: true)]
        };
        screen.Tablet.CallDrafts.KeepCall("colm", 0, ShopId, updatedDraft);
        await screen.Type("product-search", "Plasters");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Low (1)"));
        Assert.Contains("Low (1)", screen.Renderer.Text(screen.Id));

        // Add the third product: cached OnOrder, break prompt, and Low (0) all update.
        await screen.Pick("Plasters");
        await screen.Type("line-quantity", "3");
        await screen.Click("Add to order");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("3 lines"));
        Assert.Contains("3 on order", screen.Renderer.Text(screen.Id));
        Assert.Contains("2 more for €1.20 each — save €1.50 on 5", screen.Renderer.Text(screen.Id));
        Assert.Contains("Low (0)", screen.Renderer.Text(screen.Id));
    }
}
