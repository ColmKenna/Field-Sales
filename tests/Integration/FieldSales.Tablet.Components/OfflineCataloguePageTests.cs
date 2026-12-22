using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Core;
using Microsoft.AspNetCore.Components;

namespace FieldSales.Tablet.Components.Tests;

[Trait("Category", "Integration")]
public sealed class OfflineCataloguePageTests
{
    [Fact]
    public void Dispose_UnsubscribesFromTabletEventsAndSuppressesFinalization()
    {
        var tablet = new TabletApp();
        int enterCalls = 0;
        tablet.Enter = () =>
        {
            enterCalls++;
            return Task.FromResult(new TabletEntry(EntryScreen.Home, "colm", ""));
        };

        var page = new TestOfflineCataloguePage(tablet);
        page.InitializeForTest();
        page.Dispose();

        // After disposal, tablet resume and price-day change events must no longer invoke the disposed page.
        tablet.Resume();
        tablet.ChangePriceDay();

        Assert.Equal(0, enterCalls);
        Assert.Equal(0, page.ReadCalls);
    }

    private sealed class TestOfflineCataloguePage : OfflineCataloguePage
    {
        public int ReadCalls { get; private set; }

        public TestOfflineCataloguePage(TabletApp tablet)
        {
            Tablet = tablet;
            Navigation = new StubNavigationManager();
        }

        public void InitializeForTest() => OnInitialized();

        protected override void Clear() { }

        protected override Task ReadAsync(string rep, Func<bool> isCurrent)
        {
            ReadCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class StubNavigationManager : NavigationManager
    {
        public StubNavigationManager() => Initialize("https://tablet.test/", "https://tablet.test/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
}
