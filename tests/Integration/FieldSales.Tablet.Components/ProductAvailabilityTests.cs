using FieldSales.Catalogue.Contracts;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

public sealed partial class NewOrderComponentTests
{
    [Theory]
    [InlineData(true, false, false, "Unavailable — retired")]
    [InlineData(false, true, false, "Back in stock around 25 Oct")]
    [InlineData(false, false, false, "Temporarily out of stock")]
    [InlineData(false, true, true, "Back in stock around 25 Oct (as of Mon 21 Sep)")]
    public async Task Should_ShowAnIconAndReasonWithoutOfferingAnOrder_When_SearchingOrBrowsing(
        bool retired, bool dated, bool stale, string expected)
    {
        PadCategory category = new(Guid.NewGuid(), null, "Health");
        ProductSearchResult product = Catalogue[0] with
        {
            Name = retired ? "Autumn Cough Syrup 100ml" : "SPF30 Sun Lotion 200ml",
            CategoryId = category.Id,
            Availability = ProductOrderability.Of(new(retired ? ProductAvailabilityState.Unavailable
                : ProductAvailabilityState.TemporarilyUnavailable, dated ? new DateOnly(2026, 10, 25) : null))
        };
        FakeOrders orders = new() { Products = [product] };
        await using Screen screen = Open(orders, index: new("generation", [product], [category]));
        DateTimeOffset synced = new(2026, 9, 21, 7, 42, 0, TimeSpan.Zero);
        screen.Tablet.Enter = () => Task.FromResult(new TabletEntry(EntryScreen.Home, "colm", "")
        {
            AvailabilityAsOf = TabletAvailability.AsOf(synced, synced.AddDays(stale ? 1 : 0))
        });
        await screen.Show();
        await Expand(screen, "Health");
        Assert.Contains(expected, screen.Renderer.Text(screen.Id));
        Assert.Contains("disabled", screen.Renderer.LabelledButton(screen.Id, $"Add {product.Name}").Keys);
        await screen.Type("product-search", product.Name);
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("1 matching product"));
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("ⓧ", text);
        Assert.Contains(expected, text);
        if (!stale) Assert.DoesNotContain("as of", text);
        Assert.DoesNotContain("line-quantity", screen.Renderer.AttributeValues(screen.Id, "id"));
        Assert.Empty(orders.Calls);
    }

    [Fact]
    public async Task Should_ExplainThatAnExistingLineWillStillSend_When_TheProductIsRetired()
    {
        FakeOrders orders = new();
        Guid id = Guid.NewGuid();
        orders.Add("colm", id, ShopId, Catalogue[0].Id, 6m);
        ProductSearchResult retired = Catalogue[0] with
        {
            Availability = ProductOrderability.Of(new(ProductAvailabilityState.Unavailable))
        };
        await using Screen screen = Open(orders, index: new("new-day", [retired]));
        await screen.ShowOrder(id);
        Assert.Contains("Unavailable since you added it — will still be sent", screen.Renderer.Text(screen.Id));
        Assert.Contains("Mark Ready to Send", screen.Renderer.Buttons(screen.Id));
        await screen.ClickLabelled($"Change {retired.Name}");
        await screen.Type("edit-quantity", "7");
        Assert.NotNull(screen.Renderer.ButtonAttribute(screen.Id, "Save", "disabled"));
        await screen.Type("edit-quantity", "5");
        Assert.Null(screen.Renderer.ButtonAttribute(screen.Id, "Save", "disabled"));
    }
}

public sealed partial class TabletSessionScreenTests
{
    [Theory]
    [InlineData(ProductAvailabilityState.Unavailable, "Unavailable — retired")]
    [InlineData(ProductAvailabilityState.TemporarilyUnavailable, "Temporarily out of stock")]
    public async Task Should_AllowCountingButDisableAddingToAnOrder_When_AnUnavailableProductIsLow(
        ProductAvailabilityState state, string expected)
    {
        ProductSearchResult product = ColdFlu with { Availability = ProductOrderability.Of(new(state)) };
        CallOrders orders = new();
        await using Screen screen = await CallAtMurphysAsync(new(), orders, product);
        await screen.Click("In person");
        await CountAsync(screen, product, "3");
        await screen.ClickLabelled($"Low {product.Name}");
        Assert.Equal("3", screen.Renderer.InputValue(screen.Id, $"count-{product.Id}"));
        Assert.Contains(expected, screen.Renderer.Text(screen.Id));
        Assert.Contains("ⓧ", screen.Renderer.Text(screen.Id));
        Assert.Contains("disabled", screen.Renderer.LabelledButton(screen.Id, $"Add to order: {product.Name}").Keys);
        Assert.Empty(orders.Adds);
    }
}
