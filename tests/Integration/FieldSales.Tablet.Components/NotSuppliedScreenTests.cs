using FieldSales.Tablet.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using NotSuppliedPage = FieldSales.Tablet.Components.Pages.NotSupplied;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WI-081 (T-8.5.1): the Not supplied list behind Home's count (S9, S12, S13). Which lines are untold and what Told them and
/// Undo record are covered in Tablet.Core's NotSuppliedTests; these cover what the rep sees and taps.</summary>
[Trait("Category", "Integration")]
public sealed class NotSuppliedScreenTests
{
    private static readonly Guid Quinns = new("48000000-0000-0000-0000-000000000081"), Careys = new("48000000-0000-0000-0000-000000000082");
    private static readonly NotSuppliedOrder QuinnsOrder = new(new("7a1f2b30-0000-0000-0000-000000000081"), Quinns, "Quinn's Centra",
        new DateOnly(2026, 9, 22),
        [new(Guid.NewGuid(), "SPF30 Sun Lotion 200ml", "no longer available"), new(Guid.NewGuid(), "Nappy Wipes 64pk", "no longer in an active range")],
        OnThisTablet: true);
    private static readonly NotSuppliedOrder CareysOrder = new(new("7a1f2b30-0000-0000-0000-000000000082"), Careys, "Carey's Pharmacy",
        new DateOnly(2026, 9, 21), [new(Guid.NewGuid(), "Hand Cream 75ml", "no longer available")]);

    [Fact] // Scenario 3 (S9)
    public async Task Should_ListEachAffectedOrderWithItsLocationLinesAndReason_When_TheCountIsOpened()
    {
        await using Screen screen = await Screen.OpenAsync(CareysOrder, QuinnsOrder);
        string text = screen.Renderer.Text(screen.Id);

        Assert.Contains("Not supplied (2)", text);
        Assert.True(text.IndexOf("Carey's Pharmacy · Order Mon 21 Sep", StringComparison.Ordinal)
            < text.IndexOf("Quinn's Centra · Order Tue 22 Sep", StringComparison.Ordinal));
        Assert.Contains("SPF30 Sun Lotion 200ml — no longer available", text);
        Assert.Contains("Nappy Wipes 64pk — no longer in an active range", text);
        Assert.Contains("Hand Cream 75ml — no longer available", text);
        Assert.Equal(3, text.Split('✕').Length - 1); // One marker per line not supplied.
        Assert.Equal(["Told them", "Told them"], screen.Renderer.Buttons(screen.Id));
        // The order this tablet sent opens its sent order (S16); one sent from another tablet has no link.
        Assert.Equal([$"/locations/{Quinns}/orders/{QuinnsOrder.OrderId}"], screen.Renderer.AttributeValues(screen.Id, "href"));
    }

    [Fact] // Scenarios 4 and 5 (S12, S13)
    public async Task Should_KeepTheToldOrderGreyedWithUndoUntilTheRepLeaves_When_JustTold()
    {
        await using Screen screen = await Screen.OpenAsync(CareysOrder, QuinnsOrder);

        await screen.Click("Told them", occurrence: 1);

        Assert.Equal([QuinnsOrder.OrderId], screen.Tablet.Told);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Not supplied (1)", text);
        Assert.Contains("Quinn's Centra · Order Tue 22 Sep", text);
        Assert.Contains("Told 14:20", text);
        Assert.Equal(["Told them", "Undo"], screen.Renderer.Buttons(screen.Id));
        Assert.Contains("not-supplied-order is-told", screen.Renderer.AttributeValues(screen.Id, "class"));

        // Back on the list later, the told order is no longer there.
        screen.Tablet.NotSupplied = _ => [CareysOrder];
        await using Screen later = await Screen.OpenAsync(screen.Tablet);
        Assert.DoesNotContain("Quinn's Centra", later.Renderer.Text(later.Id));
        Assert.Contains("Not supplied (1)", later.Renderer.Text(later.Id));
    }

    [Fact] // Scenario 6 (S13)
    public async Task Should_CountAgain_When_UndoIsTapped()
    {
        await using Screen screen = await Screen.OpenAsync(QuinnsOrder);
        await screen.Click("Told them");

        await screen.Click("Undo");

        Assert.Equal([QuinnsOrder.OrderId], screen.Tablet.Undone);
        Assert.Contains("Not supplied (1)", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Told 14:20", screen.Renderer.Text(screen.Id));
        Assert.Equal(["Told them"], screen.Renderer.Buttons(screen.Id));
    }

    [Fact] // A Call at the shop told them while the list was open, so there is nothing left to tell.
    public async Task Should_DropTheOrder_When_NothingIsLeftToTell()
    {
        await using Screen screen = await Screen.OpenAsync(CareysOrder, QuinnsOrder);
        screen.Tablet.Tell = (_, _) => null;

        await screen.Click("Told them");

        Assert.DoesNotContain("Carey's Pharmacy", screen.Renderer.Text(screen.Id));
        Assert.Contains("Not supplied (1)", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_SayEveryShopHasBeenTold_When_NothingIsLeft()
    {
        await using Screen screen = await Screen.OpenAsync();

        Assert.Contains("Not supplied (0)", screen.Renderer.Text(screen.Id));
        Assert.Contains("Every shop has been told about the lines that couldn't be supplied.", screen.Renderer.Text(screen.Id));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_LabelCardsAndButtonsAnnounceStatusAndRestoreFocus_When_ToldAndUndone()
    {
        await using Screen screen = await Screen.OpenAsync(CareysOrder, QuinnsOrder);
        string initialMarkup = screen.Renderer.Markup(screen.Id);

        Assert.Contains("<h1 id=\"not-supplied-heading\" tabindex=\"-1\">Not supplied (2)</h1>", initialMarkup);
        Assert.Contains("<div class=\"sr-only\" role=\"status\" aria-live=\"polite\" aria-atomic=\"true\"></div>", initialMarkup);
        Assert.Contains($"aria-labelledby=\"not-supplied-order-{CareysOrder.OrderId:N}\"", initialMarkup);
        Assert.Contains($"<h2 id=\"not-supplied-order-{CareysOrder.OrderId:N}\">", initialMarkup);
        Assert.Contains($"aria-labelledby=\"not-supplied-order-{QuinnsOrder.OrderId:N}\"", initialMarkup);
        Assert.Contains($"<h2 id=\"not-supplied-order-{QuinnsOrder.OrderId:N}\">", initialMarkup);
        Assert.Contains($"Told them for {CareysOrder.Title}", screen.Renderer.AttributeValues(screen.Id, "aria-label"));
        Assert.Contains($"Told them for {QuinnsOrder.Title}", screen.Renderer.AttributeValues(screen.Id, "aria-label"));

        await screen.Click("Told them", occurrence: 1);

        string toldMarkup = screen.Renderer.Markup(screen.Id);
        Assert.Contains($"Undo told them for {QuinnsOrder.Title}", screen.Renderer.AttributeValues(screen.Id, "aria-label"));
        Assert.Contains($"<div class=\"sr-only\" role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Told 14:20 for {QuinnsOrder.Title}.</div>", toldMarkup);
        Assert.Equal([($"not-supplied-undo-{QuinnsOrder.OrderId:N}", "not-supplied-heading")], screen.JS.FocusCalls);

        await screen.Click("Undo");

        string undoneMarkup = screen.Renderer.Markup(screen.Id);
        Assert.Contains($"<div class=\"sr-only\" role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Undone for {QuinnsOrder.Title}.</div>", undoneMarkup);
        Assert.Equal([
            ($"not-supplied-undo-{QuinnsOrder.OrderId:N}", "not-supplied-heading"),
            ($"not-supplied-tell-{QuinnsOrder.OrderId:N}", "not-supplied-heading")
        ], screen.JS.FocusCalls);
    }

    [Fact]
    public async Task Should_MoveFocusToNextCardOrHeading_When_ACardIsRemovedAfterTold()
    {
        await using Screen screen = await Screen.OpenAsync(CareysOrder, QuinnsOrder);
        screen.Tablet.Tell = (_, _) => null;

        // Removing the first card focuses the next card's action button with heading fallback.
        await screen.Click("Told them", occurrence: 0);
        Assert.Equal([($"not-supplied-tell-{QuinnsOrder.OrderId:N}", "not-supplied-heading")], screen.JS.FocusCalls);
        Assert.Contains("<div class=\"sr-only\" role=\"status\" aria-live=\"polite\" aria-atomic=\"true\">Already told. Removed from the list.</div>", screen.Renderer.Markup(screen.Id));

        // Removing the last remaining card falls back to the page heading.
        await screen.Click("Told them", occurrence: 0);
        Assert.Equal([
            ($"not-supplied-tell-{QuinnsOrder.OrderId:N}", "not-supplied-heading"),
            ("not-supplied-heading", null)
        ], screen.JS.FocusCalls);
    }

    private sealed class Screen : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        public TabletApp Tablet { get; }
        public TabletTestNavigation Navigation { get; } = new("http://localhost/not-supplied");
        public DialogJsRuntime JS { get; } = new();
        public TabletTestRenderer Renderer { get; }
        public int Id { get; }

        private Screen(TabletApp tablet)
        {
            Tablet = tablet;
            services = new ServiceCollection().AddLogging().AddSingleton(Tablet)
                .AddSingleton<NavigationManager>(Navigation).AddSingleton<IJSRuntime>(JS).BuildServiceProvider();
            Renderer = new(services, services.GetRequiredService<ILoggerFactory>());
            Id = Renderer.Attach(typeof(NotSuppliedPage));
        }

        public static Task<Screen> OpenAsync(params NotSuppliedOrder[] orders) => OpenAsync(new TabletApp { NotSupplied = _ => orders });

        public static async Task<Screen> OpenAsync(TabletApp tablet)
        {
            Screen screen = new(tablet);
            await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.Open(screen.Id, []));
            await screen.Renderer.UntilAsync(() => !screen.Renderer.Text(screen.Id).Contains("Opening the list", StringComparison.Ordinal));
            return screen;
        }

        public Task Click(string text, int occurrence = 0) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Click(Id, text, occurrence));

        public async ValueTask DisposeAsync()
        {
            try { await Renderer.DisposeAsync(); }
            finally { await services.DisposeAsync(); }
        }
    }
}
