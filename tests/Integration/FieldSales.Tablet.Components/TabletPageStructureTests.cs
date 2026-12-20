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
}
