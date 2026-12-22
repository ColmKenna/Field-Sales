using System.Text.RegularExpressions;
using FieldSales.Ordering.Contracts;
using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Core;
using FieldSales.Tests.Accessibility;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WCAG 2.2 page titles, tab semantics, status messages and focus order on the tablet's screens (SC 2.4.2, 4.1.2,
/// 4.1.3, 2.4.3, 2.5.3).</summary>
public sealed partial class TabletSessionScreenTests
{
    private static string TabletFile(string path) => File.ReadAllText(Path.Combine(Stylesheet.RepositoryRoot(), "src", "FieldSales.Tablet", path));

    [Fact]
    public void Should_NameEveryScreenInTheTitle_When_ARouteOpens()
    {
        string pages = Path.Combine(Stylesheet.RepositoryRoot(), "src", "FieldSales.Tablet", "Components", "Pages");
        List<string> titles = [];
        foreach (string page in Directory.EnumerateFiles(pages, "*.razor").Where(page => File.ReadAllText(page).Contains("@page \"", StringComparison.Ordinal)))
        {
            MatchCollection found = Regex.Matches(File.ReadAllText(page), "<PageTitle>(?<title>[^<]+)</PageTitle>");
            Assert.True(found.Count == 1, $"{Path.GetFileName(page)} needs one <PageTitle>, has {found.Count}");
            Assert.EndsWith(" · Field Sales", found[0].Groups["title"].Value);
            titles.Add(found[0].Groups["title"].Value);
        }
        Assert.Equal(titles.Count, titles.Distinct().Count());
        // PageTitle only reaches <head> through a HeadOutlet root component.
        Assert.Contains("<RootComponent Selector=\"head::after\" ComponentType=\"{x:Type web:HeadOutlet}\" />", TabletFile("MainPage.xaml"));
    }

    [Fact]
    public void Should_AnnounceTheAppError_When_BlazorShowsIt() =>
        Assert.Contains("<div id=\"blazor-error-ui\" role=\"alert\"", TabletFile("wwwroot/index.html"));

    [Fact]
    public async Task Should_TieEachOrderTabToItsPanelAndKeepOnlyTheChosenTabInTheTabOrder_When_OrderEntryOpens()
    {
        TabletOrder order = ShopOrders.Holding(null, (ColdFlu, 2m));
        (Screen screen, _) = await OrderWithNoCallAsync(order, Carrying(new(2026, 9, 15), [Lozenges, Plasters]));
        await using Screen disposing = screen;

        string markup = screen.Renderer.Markup(screen.Id);
        Assert.Contains("<button type=\"button\" role=\"tab\" id=\"order-tab-pad\" aria-controls=\"order-entry-panel\" aria-selected=\"true\" tabindex=\"0\">Order pad</button>", markup);
        Assert.Contains("<button type=\"button\" role=\"tab\" id=\"order-tab-low\" aria-controls=\"order-entry-panel\" aria-selected=\"false\" tabindex=\"-1\">Low (2)</button>", markup);
        Assert.Contains("<div id=\"order-entry-panel\" role=\"tabpanel\" aria-labelledby=\"order-tab-pad\">", markup);
    }

    [Theory]
    [InlineData("Order pad", "ArrowRight", "order-tab-low")]
    [InlineData("Order pad", "End", "order-tab-low")]
    [InlineData("Order pad", "ArrowLeft", "order-tab-low")] // wraps
    public async Task Should_ChooseAndFocusTheNextTab_When_AnArrowKeyIsPressed(string from, string key, string focused)
    {
        TabletOrder order = ShopOrders.Holding(null, (ColdFlu, 2m));
        (Screen screen, _) = await OrderWithNoCallAsync(order, Carrying(new(2026, 9, 15), [Lozenges, Plasters]));
        await using Screen disposing = screen;

        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.KeyDown(screen.Id, from, key));

        Assert.Equal([focused], screen.JS.Focused);
        Assert.Contains("<div id=\"order-entry-panel\" role=\"tabpanel\" aria-labelledby=\"order-tab-low\">", screen.Renderer.Markup(screen.Id));
        Assert.Equal(["Throat Lozenges 36s: not added", "Plasters 20s: not added"], LowRows(screen));

        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.KeyDown(screen.Id, "Low (2)", "Home"));
        Assert.Equal([focused, "order-tab-pad"], screen.JS.Focused);
        Assert.Contains("aria-labelledby=\"order-tab-pad\"", screen.Renderer.Markup(screen.Id));
    }

    [Fact]
    public async Task Should_IgnoreOtherKeys_When_ATabHasFocus()
    {
        TabletOrder order = ShopOrders.Holding(null, (ColdFlu, 2m));
        (Screen screen, _) = await OrderWithNoCallAsync(order, Carrying(new(2026, 9, 15), [Lozenges, Plasters]));
        await using Screen disposing = screen;

        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.KeyDown(screen.Id, "Order pad", "Enter"));

        Assert.Empty(screen.JS.Focused);
        Assert.Contains("aria-labelledby=\"order-tab-pad\"", screen.Renderer.Markup(screen.Id));
    }

    [Fact]
    public async Task Should_LabelTheProgressBarWithItsCount_When_WorkIsBeingSent()
    {
        TaskCompletionSource<SyncOutcome> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.CountWaiting = rep => rep == "colm" ? 2 : 0;
        screen.Tablet.SyncWork = (_, _) => pending.Task;
        await screen.Open(new());
        Task syncing = screen.Click("Sync now");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Sending 1 of 2…"));

        string markup = screen.Renderer.Markup(screen.Id);
        Assert.Contains("<p id=\"sync-progress-label\" role=\"status\">Sending 1 of 2…</p>", markup);
        Assert.Contains("<progress aria-labelledby=\"sync-progress-label\"", markup);

        pending.SetResult(new(SyncStatus.Completed, "Last synced 07:42", null) { Upload = new(2, 2) });
        await syncing;
    }

    [Fact]
    public async Task Should_NameEachItemsActionsAndMoveFocusIntoAndOutOfTheReview_When_AnItemIsReviewed()
    {
        await using Screen screen = new(typeof(Sync));
        UnsentView call = WaitingItem(UnsentKind.Call);
        screen.Tablet.ReadViews = _ => [call];
        await screen.Open(new());
        Assert.Contains("Open Call, Quinn's Centra", screen.Renderer.AttributeValues(screen.Id, "aria-label"));
        Assert.Contains("Delete Call, Quinn's Centra", screen.Renderer.AttributeValues(screen.Id, "aria-label"));

        await screen.Click("Open");
        Assert.Equal(["review-heading"], screen.JS.Focused);
        Assert.Contains("<h2 id=\"review-heading\" tabindex=\"-1\">", screen.Renderer.Markup(screen.Id));

        await screen.Click("Back to unsent items");
        Assert.Equal(["review-heading", $"unsent-open-{call.Item.Id:N}"], screen.JS.Focused);
        Assert.Contains($"id=\"unsent-open-{call.Item.Id:N}\"", screen.Renderer.Markup(screen.Id));
    }

    [Fact]
    public async Task Should_UseButtonReviewTriggerAndRestoreFocus_When_NonRejectedUnsentItemIsReviewed()
    {
        await using Screen screen = new(typeof(Sync));
        UnsentView ready = WaitingItem(UnsentKind.Call) with { Item = WaitingItem(UnsentKind.Call).Item with { Rejection = null } };
        screen.Tablet.ReadViews = _ => [ready];
        screen.Tablet.ReadSummary = _ => new(1, 0, 1);
        await screen.Open(new());

        string markup = screen.Renderer.Markup(screen.Id);
        Assert.DoesNotContain("href=\"#unsent-review\"", markup);
        Assert.Contains($"<button type=\"button\" class=\"unsent-item-trigger\" id=\"unsent-open-{ready.Item.Id:N}\"", markup);

        await screen.ClickContaining("Quinn's Centra");
        Assert.Equal(["review-heading"], screen.JS.Focused);

        await screen.Click("Back to unsent items");
        Assert.Equal(["review-heading", $"unsent-open-{ready.Item.Id:N}"], screen.JS.Focused);
    }

    [Fact]
    public async Task Should_FallBackFocusToSyncHeading_When_RejectedItemIsDeleted()
    {
        await using Screen screen = new(typeof(Sync));
        UnsentView rejected = WaitingItem(UnsentKind.Call);
        bool deleted = false;
        screen.Tablet.ReadViews = _ => deleted ? [] : [rejected];
        screen.Tablet.ReadSummary = _ => deleted ? new(0, 0, 0) : new(1, 0, 0, 1);
        screen.Tablet.ChangeRejected = (_, _, _, isDelete, confirmed) =>
        {
            Assert.True(isDelete && confirmed);
            deleted = true;
            return Task.FromResult(true);
        };
        await screen.Open(new());

        Assert.Contains("<h1 id=\"sync-heading\" tabindex=\"-1\">Sync</h1>", screen.Renderer.Markup(screen.Id));

        await screen.Click("Delete");
        await screen.Click("Delete item");

        Assert.Equal(["sync-heading"], screen.JS.Focused);
    }

    [Fact]
    public async Task Should_AnnounceProductPaginationThroughMountedLiveRegion_When_PagingProducts()
    {
        await using Screen screen = new(typeof(Products));
        OfflineProductRow first = new(Guid.NewGuid(), "P-01", "Vitamin C 500mg");
        OfflineProductRow second = new(Guid.NewGuid(), "P-02", "Vitamin D 1000IU");
        screen.Tablet.ProductsPage = (_, page) => page == 0
            ? new([first], true)
            : new([second], false);

        await screen.Open(new());
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Page 1"));

        Assert.Contains("<span role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Page 1</span>", screen.Renderer.Markup(screen.Id));

        await screen.Click("Next");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Page 2"));

        Assert.Contains("<span role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Page 2</span>", screen.Renderer.Markup(screen.Id));
        Assert.Empty(screen.JS.Focused);
    }

    [Fact]
    public async Task Should_AnnounceNonTruncatedSearchMatchCountsThroughMountedLiveRegion_When_SearchingInRecordCall()
    {
        SavedCalls calls = new();
        CallOrders orders = new();
        await using Screen screen = await CallAtMurphysAsync(calls, orders, ColdFlu, Tea);
        await screen.Click("In person");
        await screen.Click("Add product");

        // Live region is mounted before typing so assistive technologies observe updates without focus shifts.
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"></div>", screen.Renderer.Markup(screen.Id));

        await screen.Type("stock-search", "vitamin d");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("1 matching product"));
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>1 matching product</p></div>", screen.Renderer.Markup(screen.Id));

        await screen.Type("stock-search", "product 0");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("matching products"));
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>", screen.Renderer.Markup(screen.Id));
        Assert.Contains("matching products</p></div>", screen.Renderer.Markup(screen.Id));

        await screen.Type("stock-search", "NoSuchProduct");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("No products match"));
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>No products match 'NoSuchProduct'</p></div>", screen.Renderer.Markup(screen.Id));
        Assert.Empty(screen.JS.Focused);
    }

    [Fact]
    public async Task Should_StartAddToOrderAccessibleNameWithVisibleLabelAndUseLiveRegionInPopover_When_LowItemIsOrderedInRecordCall()
    {
        SavedCalls calls = new();
        CallOrders orders = new();
        await using Screen screen = await LowAtMurphysAsync(calls, orders);

        string? label = screen.Renderer.ButtonAttribute(screen.Id, "Add to order", "aria-label");
        Assert.NotNull(label);
        Assert.StartsWith("Add to order", label, StringComparison.Ordinal);

        await screen.ClickLabelled(label);
        string markup = screen.Renderer.Markup(screen.Id);
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p class=\"popover-price\">€8.95 · list price</p></div>", markup);
    }

    [Fact]
    public async Task Should_KeepLocationSearchStatusRegionMountedAcrossIdleAndSearchStates()
    {
        await using Screen screen = new(typeof(LocationSearch));
        screen.Tablet.ReadLocationIndexFunc = _ => new LocationSearchIndex("g1", [
            new(Guid.NewGuid(), "Murphy's Pharmacy", "Arklow", "Murphy Retail"),
            new(Guid.NewGuid(), "Quinn's Centra", "Wicklow", "Quinn Retail")
        ]);
        await screen.Open(new());
        await screen.Until(() => !screen.Renderer.Text(screen.Id).Contains("Opening shops"));

        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"></div>", screen.Renderer.Markup(screen.Id));

        await screen.Type("shop-query", "Murphy");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("1 matching shops"));
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>1 matching shops</p></div>", screen.Renderer.Markup(screen.Id));

        await screen.Type("shop-query", "Nowhere");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("No assigned locations match 'Nowhere'"));
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>No assigned locations match 'Nowhere'</p>", screen.Renderer.Markup(screen.Id));
    }

    [Fact]
    public async Task Should_KeepFilterAndPickerLiveRegionsMountedAndNumberCompetitorNoteLabels_When_RecordingACall()
    {
        await using Screen screen = await CompetitorCallAsync(new());

        // Phone channel FilterOrSearch mounts its LiveStatusRegion even when filter is empty.
        await screen.Click("Phone");
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"></div>", screen.Renderer.Markup(screen.Id));

        await screen.Type("stock-filter", "NoSuchProduct");
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("No products match 'NoSuchProduct'"));
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>No products match 'NoSuchProduct'</p></div>", screen.Renderer.Markup(screen.Id));

        // Add two competitor notes and verify numbered labels and legends plus mounted picker live regions.
        int first = await AddNoteAsync(screen, "First note");
        int second = await AddNoteAsync(screen, "Second note");
        string notesMarkup = screen.Renderer.Markup(screen.Id);
        Assert.Contains($"<label for=\"competitor-note-{first}\">Note {first} — What did you see?</label>", notesMarkup);
        Assert.Contains($"<label for=\"competitor-note-{second}\">Note {second} — What did you see?</label>", notesMarkup);
        Assert.Contains($"<legend>Link note {first} to</legend>", notesMarkup);
        Assert.Contains($"<legend>Link note {second} to</legend>", notesMarkup);

        await screen.ClickLabelled($"Link note {first} to Products");
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"></div>", screen.Renderer.Markup(screen.Id));
        await screen.Type($"note-{first}-product-search", "NoSuchItem");
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>No products match 'NoSuchItem'</p></div>", screen.Renderer.Markup(screen.Id));

        await screen.ClickLabelled($"Link note {second} to Category");
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"></div>", screen.Renderer.Markup(screen.Id));
        await screen.Type($"note-{second}-category-search", "NoSuchCategory");
        Assert.Contains("<div role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"><p>No categories match 'NoSuchCategory'</p></div>", screen.Renderer.Markup(screen.Id));
    }
}
