using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace FieldSales.Tablet.Components.Tests;

[Trait("Category", "Integration")]
public sealed class LocationSearchComponentTests
{
    private static List<HomeLocation> Shops(int count, string prefix = "Shop") =>
        Enumerable.Range(1, count)
            .Select(i => new HomeLocation(Guid.NewGuid(), $"{prefix} {i:D3}", $"Town {i:D3}", "Retail Group"))
            .ToList();

    [Fact]
    public async Task Should_RenderSemanticListWithoutPagination_When_MatchesDoNotExceedOnePage()
    {
        List<HomeLocation> locations =
        [
            new(Guid.NewGuid(), "Murphy's Pharmacy", "Rathdrum", "Murphy Group"),
            new(Guid.NewGuid(), "Murphy's Stores", "Aughrim", "Murphy Group")
        ];
        await using Screen screen = new(locations);
        await screen.OpenAsync();

        await screen.TypeAsync("Murphy");
        await screen.UntilAsync(() => screen.Renderer.Text(screen.Id).Contains("2 matching shops"));

        string markup = screen.Renderer.Markup(screen.Id);
        Assert.Contains("<ul class=\"search-results\">", markup);
        Assert.Contains("<li><a class=\"shop-result\"", markup);
        Assert.Contains("<strong>Murphy's Pharmacy</strong><span>Rathdrum</span>", markup);
        Assert.Contains("<strong>Murphy's Stores</strong><span>Aughrim</span>", markup);
        Assert.DoesNotContain("product-pages", markup);
        Assert.DoesNotContain("Previous", screen.Renderer.Buttons(screen.Id));
        Assert.DoesNotContain("Next", screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_OmitPaginationControls_When_MatchCountEqualsPageSize()
    {
        await using Screen screen = new(Shops(ProductSearchIndex.MaximumResults, "Corner Shop"));
        await screen.OpenAsync();

        await screen.TypeAsync("Corner");
        await screen.UntilAsync(() => screen.Renderer.Text(screen.Id).Contains($"{ProductSearchIndex.MaximumResults} matching shops"));

        Assert.Equal(ProductSearchIndex.MaximumResults, screen.ShopResultLinks().Count);
        Assert.DoesNotContain("Previous", screen.Renderer.Buttons(screen.Id));
        Assert.DoesNotContain("Next", screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_PaginateResultsInBoundedPagesWithLiveStatus_When_MatchesExceedPageSize()
    {
        await using Screen screen = new(Shops(120, "Centra"));
        await screen.OpenAsync();

        await screen.TypeAsync("Centra");
        await screen.UntilAsync(() => screen.Renderer.Text(screen.Id).Contains("120 matching shops"));

        // Page 1: items 001..050
        Assert.Equal(50, screen.ShopResultLinks().Count);
        Assert.Contains("Centra 001", screen.Renderer.Text(screen.Id));
        Assert.Contains("Centra 050", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Centra 051", screen.Renderer.Text(screen.Id));
        Assert.Contains("<span role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Page 1 of 3</span>", screen.Renderer.Markup(screen.Id));
        Assert.Contains("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, "Previous"));
        Assert.DoesNotContain("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, "Next"));

        // Page 2: items 051..100
        await screen.ClickAsync("Next");
        Assert.Equal(50, screen.ShopResultLinks().Count);
        Assert.DoesNotContain("Centra 050", screen.Renderer.Text(screen.Id));
        Assert.Contains("Centra 051", screen.Renderer.Text(screen.Id));
        Assert.Contains("Centra 100", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Centra 101", screen.Renderer.Text(screen.Id));
        Assert.Contains("<span role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Page 2 of 3</span>", screen.Renderer.Markup(screen.Id));
        Assert.DoesNotContain("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, "Previous"));
        Assert.DoesNotContain("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, "Next"));

        // Page 3: items 101..120
        await screen.ClickAsync("Next");
        Assert.Equal(20, screen.ShopResultLinks().Count);
        Assert.DoesNotContain("Centra 100", screen.Renderer.Text(screen.Id));
        Assert.Contains("Centra 101", screen.Renderer.Text(screen.Id));
        Assert.Contains("Centra 120", screen.Renderer.Text(screen.Id));
        Assert.Contains("<span role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Page 3 of 3</span>", screen.Renderer.Markup(screen.Id));
        Assert.DoesNotContain("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, "Previous"));
        Assert.Contains("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, "Next"));

        // Back to Page 2
        await screen.ClickAsync("Previous");
        Assert.Equal(50, screen.ShopResultLinks().Count);
        Assert.Contains("Centra 051", screen.Renderer.Text(screen.Id));
        Assert.Contains("Page 2 of 3", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_ResetToFirstPage_When_QueryChangesOrClears()
    {
        List<HomeLocation> locations = [.. Shops(65, "Alpha"), .. Shops(60, "Beta")];
        await using Screen screen = new(locations);
        await screen.OpenAsync();

        await screen.TypeAsync("Alpha");
        await screen.UntilAsync(() => screen.Renderer.Text(screen.Id).Contains("65 matching shops"));

        await screen.ClickAsync("Next");
        Assert.Contains("Page 2 of 2", screen.Renderer.Text(screen.Id));
        Assert.Contains("Alpha 051", screen.Renderer.Text(screen.Id));

        // Changing query resets back to page 1.
        await screen.TypeAsync("Beta");
        await screen.UntilAsync(() => screen.Renderer.Text(screen.Id).Contains("60 matching shops"));
        Assert.Contains("Page 1 of 2", screen.Renderer.Text(screen.Id));
        Assert.Contains("Beta 001", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Beta 051", screen.Renderer.Text(screen.Id));

        // Move to page 2, then Clear and search again -> starts on page 1.
        await screen.ClickAsync("Next");
        Assert.Contains("Page 2 of 2", screen.Renderer.Text(screen.Id));

        await screen.ClickAsync("Clear");
        Assert.Empty(screen.ShopResultLinks());
        Assert.DoesNotContain("Page", screen.Renderer.Text(screen.Id));

        await screen.TypeAsync("Alpha");
        await screen.UntilAsync(() => screen.Renderer.Text(screen.Id).Contains("65 matching shops"));
        Assert.Contains("Page 1 of 2", screen.Renderer.Text(screen.Id));
        Assert.Contains("Alpha 001", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_OmitResultsListAndPagination_When_NoLocationsMatch()
    {
        await using Screen screen = new(Shops(5, "Doyle"));
        await screen.OpenAsync();

        await screen.TypeAsync("Quinn");
        await screen.UntilAsync(() => screen.Renderer.Text(screen.Id).Contains("No assigned locations match 'Quinn'"));

        string markup = screen.Renderer.Markup(screen.Id);
        Assert.DoesNotContain("search-results", markup);
        Assert.DoesNotContain("product-pages", markup);
    }

    private sealed class Screen : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        public TabletApp Tablet { get; }
        public TabletTestNavigation Navigation { get; } = new("http://localhost/locations/search");
        public DialogJsRuntime JS { get; } = new();
        public TabletTestRenderer Renderer { get; }
        public int Id { get; }

        public Screen(IEnumerable<HomeLocation> locations)
        {
            LocationSearchIndex index = new("gen-1", locations);
            Tablet = new() { ReadLocations = _ => index };
            services = new ServiceCollection().AddLogging().AddSingleton(Tablet)
                .AddSingleton<NavigationManager>(Navigation)
                .AddSingleton<IJSRuntime>(JS)
                .BuildServiceProvider();
            Renderer = new(services, services.GetRequiredService<ILoggerFactory>());
            Id = Renderer.Attach(typeof(LocationSearch));
        }

        public async Task OpenAsync()
        {
            await Renderer.Dispatcher.InvokeAsync(() => Renderer.Open(Id, new()));
            await UntilAsync(() => !Renderer.Text(Id).Contains("Opening shops…"));
        }

        public Task TypeAsync(string text) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Type(Id, "shop-query", text));
        public Task ClickAsync(string buttonText) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Click(Id, buttonText));
        public Task UntilAsync(Func<bool> predicate) => Renderer.UntilAsync(predicate);
        public IReadOnlyList<string> ShopResultLinks() =>
            Renderer.AttributeValues(Id, "class").Where(value => value == "shop-result").ToArray();

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Renderer.DisposeAsync();
            }
            finally
            {
                await services.DisposeAsync();
            }
        }
    }
}
