using FieldSales.Snapshot.Contracts;
using FieldSales.Tablet.Core;
using FieldSales.Tablet.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FieldSales.Tablet.Components.Tests;

[Trait("Category", "Integration")]
public sealed class LocationDetailComponentTests
{
    private static readonly Guid ShopId = Guid.Parse("55000000-0000-0000-0000-000000000001");
    private static OfflineLocationDetail Shop(bool assigned = true, bool contact = true) => new(
        new SnapshotLocation(ShopId, "Doyle's Shop", Guid.NewGuid(), "Doyle Retail",
            new(Guid.NewGuid(), "Arklow", "Wicklow"), "Y14 X2F9", contact
                ? new(Guid.NewGuid(), "Mary Hickey", "Owner", "+353 402 31234", "mary@example.test") : null), assigned, !assigned);

    [Fact]
    public async Task Should_ShowAddressContactAndEqualActions_When_AssignedShopIsOpenedOffline()
    {
        await using var screen = new Screen((_, _) => Shop());
        await screen.Open(ShopId);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Doyle", text);
        Assert.Contains("Arklow", text);
        Assert.Contains("Wicklow", text);
        Assert.Contains("Y14 X2F9", text);
        Assert.Contains("Mary Hickey", text);
        Assert.Contains("Main contact: Mary Hickey", text);
        Assert.Contains("+353 402 31234", text);
        Assert.Contains("mary@example.test", text);
        Assert.Equal(new[] { "Record Call", "New Order" }, screen.Renderer.Buttons(screen.Id));
        Assert.Equal(2, screen.Renderer.AttributeValues(screen.Id, "class").Count(value => value == "primary"));
        Assert.Contains("shop-actions", screen.Renderer.AttributeValues(screen.Id, "class"));
        Assert.Contains("<div class=\"shop-actions\" role=\"group\" aria-label=\"Start work at this shop\">", screen.Renderer.Markup(screen.Id));
    }

    [Fact]
    public async Task Should_ShowInactiveMainContactInIdentityBlock_When_SnapshotContainsReplacementGap()
    {
        OfflineLocationDetail shop = Shop();
        shop = shop with { Location = shop.Location with { MainContact = null,
            MainContactReplacement = new(Guid.NewGuid(), "Mary Walsh", true) } };
        await using var screen = new Screen((_, _) => shop);
        await screen.Open(ShopId);
        Assert.Contains("Main contact: Mary Walsh (inactive) — replacement needed", screen.Renderer.TextWithinClass(screen.Id, "shop-identity"));
        Assert.DoesNotContain("No main contact in your downloaded data.", screen.Renderer.Text(screen.Id));
        Assert.Equal(new[] { "Record Call", "New Order" }, screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_KeepReplacementStateWithNoActions_When_AnUnsentOrderRetainsTheShop()
    {
        OfflineLocationDetail shop = Shop(assigned: false);
        shop = shop with { Location = shop.Location with { MainContact = null,
            MainContactReplacement = new(Guid.NewGuid(), "Mary Walsh", true) } };
        await using var screen = new Screen((_, _) => shop);
        await screen.Open(ShopId);
        Assert.Contains("Main contact: Mary Walsh (inactive) — replacement needed", screen.Renderer.TextWithinClass(screen.Id, "shop-identity"));
        Assert.Contains("No longer assigned to you — your existing order will still be sent", screen.Renderer.Text(screen.Id));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_KeepGapWithoutInactiveWording_When_OutgoingContactWasReactivated()
    {
        OfflineLocationDetail shop = Shop();
        shop = shop with { Location = shop.Location with { MainContact = null,
            MainContactReplacement = new(Guid.NewGuid(), "Mary Walsh", false) } };
        await using var screen = new Screen((_, _) => shop);
        await screen.Open(ShopId);
        string identity = screen.Renderer.TextWithinClass(screen.Id, "shop-identity");
        Assert.Contains("Main contact replacement needed", identity);
        Assert.Contains("Mary Walsh", identity);
        Assert.DoesNotContain("(inactive)", identity);
        Assert.DoesNotContain("Main contact: Mary Walsh", identity);
    }

    [Fact]
    public async Task Should_ClearReplacementWording_When_RefreshedSnapshotSelectsActiveMain()
    {
        OfflineLocationDetail shop = Shop();
        shop = shop with { Location = shop.Location with { MainContact = null,
            MainContactReplacement = new(Guid.NewGuid(), "Mary Walsh", true) } };
        await using var screen = new Screen((_, _) => shop);
        await screen.Open(ShopId);
        Assert.Contains("replacement needed", screen.Renderer.Text(screen.Id));
        shop = Shop();
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Tablet.Resume());
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Main contact: Mary Hickey"));
        Assert.DoesNotContain("replacement needed", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Mary Walsh", screen.Renderer.Text(screen.Id));
        Assert.Equal(2, screen.Renderer.Buttons(screen.Id).Count);
    }

    [Fact]
    public async Task Should_ShowMissingContactState_When_NoMainContactIsDownloaded()
    {
        await using var screen = new Screen((_, _) => Shop(contact: false));
        await screen.Open(ShopId);
        Assert.Contains("No main contact in your downloaded data.", screen.Renderer.Text(screen.Id));
        Assert.Equal(2, screen.Renderer.Buttons(screen.Id).Count);
    }

    [Fact] // WI-075 D2
    public async Task Should_SayNoRecentCallsOrOrders_When_NothingWasSentFromTheShop()
    {
        await using var screen = new Screen((_, _) => Shop());
        await screen.Open(ShopId);
        Assert.Contains(RecentSentWork.None, screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("/calls/", string.Join(" ", screen.Renderer.AttributeValues(screen.Id, "href")));
        Assert.DoesNotContain("/orders/", string.Join(" ", screen.Renderer.AttributeValues(screen.Id, "href")));
    }

    [Fact] // WI-075 D2, S1: each sent item opens read-only from the shop
    public async Task Should_ListTheShopsSentOrdersAndCalls_When_TheTabletSentSome()
    {
        Guid order = Guid.NewGuid(), call = Guid.NewGuid();
        await using var screen = new Screen((_, _) => Shop());
        screen.Tablet.Recent = (_, id) => id == ShopId ?
        [
            new(UnsentKind.Order, order, "Order · 2 lines · Accepted, partly sent", DateTimeOffset.UnixEpoch.AddDays(2)),
            new(UnsentKind.Call, call, "Call 3 Sep · In person · Pitch notes", DateTimeOffset.UnixEpoch.AddDays(1))
        ] : [];
        await screen.Open(ShopId);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Order · 2 lines · Accepted, partly sent", text);
        Assert.Contains("Call 3 Sep · In person · Pitch notes", text);
        Assert.DoesNotContain(RecentSentWork.None, text);
        Assert.Equal([$"/locations/{ShopId}/orders/{order}", $"/locations/{ShopId}/calls/{call}"],
            screen.Renderer.AttributeValues(screen.Id, "href").Where(href => href.Contains("/orders/") || href.Contains("/calls/")));
    }

    [Fact]
    public async Task Should_OpenRecordCallForTheShop_When_RecordCallIsTapped()
    {
        // WI-047 replaces the "isn't available yet" stub (part of scenario 2).
        await using var screen = new Screen((_, _) => Shop());
        await screen.Open(ShopId);
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.Click(screen.Id, "Record Call"));
        Assert.Equal([$"/locations/{ShopId}/calls/new"], screen.Navigation.Destinations);
        Assert.DoesNotContain("isn't available", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_OpenTheNewOrderScreenForTheShop_When_NewOrderIsTapped()
    {
        await using var screen = new Screen((_, _) => Shop());
        await screen.Open(ShopId);
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.Click(screen.Id, "New Order"));
        Assert.Equal([$"/locations/{ShopId}/orders/new"], screen.Navigation.Destinations);
        Assert.DoesNotContain("isn't available", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_ShowReassignmentNoticeAndHideActions_When_AnUnsentOrderReferencesTheShop()
    {
        await using var screen = new Screen((_, _) => Shop(assigned: false));
        await screen.Open(ShopId);
        Assert.Contains("No longer assigned to you — your existing order will still be sent", screen.Renderer.Text(screen.Id));
        Assert.Contains("assignment-notice", screen.Renderer.AttributeValues(screen.Id, "class"));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_ClearShopData_When_AccessExpiresRepChangesOrNavigationOverlaps()
    {
        OfflineLocationDetail colm = Shop();
        await using var screen = new Screen((rep, _) => rep == "colm" ? colm : null);
        await screen.Open(ShopId);
        var entry = new TaskCompletionSource<TabletEntry>();
        screen.Tablet.Enter = () => entry.Task;
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Tablet.Resume());
        Assert.DoesNotContain("Doyle", screen.Renderer.Text(screen.Id));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
        entry.SetResult(new(EntryScreen.ConnectToSignInAgain, null, "Connect"));
        await screen.Until(() => screen.Navigation.Destinations.Count > 0);
        Assert.Equal("/", screen.Navigation.Destinations.Last());

        screen.Tablet.Enter = () => Task.FromResult(new TabletEntry(EntryScreen.Home, "aoife", ""));
        await screen.Open(ShopId);
        Assert.DoesNotContain("Doyle", screen.Renderer.Text(screen.Id));
        Assert.Contains("Shop unavailable", screen.Renderer.Text(screen.Id));

        // An old route's worker read must not repopulate the screen after a new Location opens.
        screen.Tablet.Enter = () => Task.FromResult(new TabletEntry(EntryScreen.Home, "colm", ""));
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource();
        screen.Tablet.Read = (_, id) =>
        {
            if (id == ShopId)
            {
                started.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Old read was not released.");
                return colm;
            }
            return null;
        };
        Task old = screen.Open(ShopId);
        Task? newer = null;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            newer = screen.Open(Guid.NewGuid());
            await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Shop unavailable"));
        }
        finally
        {
            release.Set();
        }
        await Task.WhenAll(old, newer!);
        Assert.DoesNotContain("Doyle", screen.Renderer.Text(screen.Id));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_NotPublishTheOldShop_When_TheSessionChangesDuringAWorkerRead()
    {
        using ManualResetEventSlim release = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var screen = new Screen((_, _) =>
        {
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Read was not released.");
            return Shop();
        });
        Task opening = screen.Open(ShopId);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Tablet.SessionVersion++);
        }
        finally
        {
            release.Set();
        }
        await opening;
        Assert.DoesNotContain("Doyle", screen.Renderer.Text(screen.Id));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
    }

    private sealed class Screen : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        public TabletApp Tablet { get; }
        public TabletTestNavigation Navigation { get; } = new("http://localhost/locations/");
        public TabletTestRenderer Renderer { get; }
        public int Id { get; }

        public Screen(Func<string, Guid, OfflineLocationDetail?> read)
        {
            Tablet = new() { Read = read };
            services = new ServiceCollection().AddLogging().AddSingleton(Tablet)
                .AddSingleton<NavigationManager>(Navigation).BuildServiceProvider();
            Renderer = new(services, services.GetRequiredService<ILoggerFactory>());
            Id = Renderer.Attach(typeof(LocationDetail));
        }

        public Task Open(Guid id) => Renderer.Dispatcher.InvokeAsync(() =>
            Renderer.Open(Id, new Dictionary<string, object?> { [nameof(LocationDetail.Id)] = id }));
        public Task Until(Func<bool> predicate) => Renderer.UntilAsync(predicate);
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
