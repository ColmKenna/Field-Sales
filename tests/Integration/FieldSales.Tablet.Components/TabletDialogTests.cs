using FieldSales.Ordering.Contracts;
using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>Every tablet panel that interrupts the screen is a native modal &lt;dialog&gt; (WCAG 2.2 SC 2.1.1, 2.4.3, 4.1.2):
/// tablet-dialog.js opens it, keeps Tab inside, maps Escape to its marked cancel action and returns focus on close.</summary>
public sealed partial class TabletSessionScreenTests
{
    private static RenderedDialog OpenDialog(Screen screen, string labelledBy, string? role, string cancel)
    {
        RenderedDialog dialog = Assert.Single(screen.Renderer.Dialogs(screen.Id));
        Assert.Equal(labelledBy, dialog.Attributes["aria-labelledby"]);
        Assert.Contains(labelledBy, screen.Renderer.AttributeValues(screen.Id, "id"));
        Assert.Equal(role, dialog.Role);
        Assert.Equal([cancel], dialog.Cancel);
        Assert.Equal([dialog.Id], screen.JS.OpenIds);
        Assert.DoesNotContain("aria-modal", dialog.Attributes.Keys); // showModal() makes it modal; the attribute would only repeat it.
        return dialog;
    }

    private static void Closed(Screen screen)
    {
        Assert.Empty(screen.Renderer.Dialogs(screen.Id));
        Assert.Empty(screen.JS.OpenIds);
        Assert.Equal(screen.JS.Calls.Count(call => call == "tabletDialog.open"), screen.JS.Calls.Count(call => call == "tabletDialog.close"));
    }

    [Fact]
    public async Task Should_OpenTheCallReviewAsADialogFocusedOnSave_When_ReviewAndSaveIsTapped()
    {
        await using Screen screen = await RecordCallAsync(new());
        await screen.Click("Phone");
        await EnterNotesAsync(screen, Pitch);

        await screen.Click("Review and save");
        RenderedDialog review = OpenDialog(screen, "call-review-heading", null, "Back");
        Assert.Equal(["Save"], review.Autofocus);

        await screen.Click("Back");
        Closed(screen);
    }

    [Fact]
    public async Task Should_AskToLeaveInAnAlertDialogFocusedOnStay_When_TheRepLeavesWithUnsavedWork()
    {
        await using Screen screen = await RecordCallAsync(new());
        await screen.Click("In person");

        await screen.ClickLink("Back to shop");
        RenderedDialog leave = OpenDialog(screen, "call-leave-question", "alertdialog", "Stay");
        Assert.Equal(["Stay"], leave.Autofocus);

        await screen.Click("Stay");
        Closed(screen);
    }

    [Fact]
    public async Task Should_AskBeforeSwitchingInAnAlertDialog_When_LinkedProductsWouldBeRemoved()
    {
        await using Screen screen = await CompetitorCallAsync(new());
        await CountAsync(screen, Spf30Small, "2");
        int note = await AddNoteAsync(screen, "Competitor 250ml SPF30 on shelf");
        await screen.ClickLabelled($"Link note {note} to Products");
        await screen.ClickLabelled($"Link {Spf30Small.Name} to note {note}");

        await screen.ClickLabelled($"Link note {note} to Range");
        RenderedDialog switching = OpenDialog(screen, $"note-switch-{note}", "alertdialog", "Cancel");
        Assert.Equal(["Cancel"], switching.Autofocus);

        await screen.Click("Cancel");
        Closed(screen);
    }

    [Fact]
    public async Task Should_ConfirmDeletingUnsentWorkInAnAlertDialogFocusedOnKeep_When_DeleteIsTapped()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.ReadViews = _ => [WaitingItem(UnsentKind.Call)];
        await screen.Open(new());

        await screen.Click("Delete");
        RenderedDialog delete = OpenDialog(screen, "delete-heading", "alertdialog", "Keep item");
        Assert.Equal(["Keep item"], delete.Autofocus);

        await screen.Click("Keep item");
        Closed(screen);
    }

    [Fact]
    public async Task Should_ConfirmDeletingTheOrderInAnAlertDialogFocusedOnTheSafeChoice_When_DeleteOrderIsTapped()
    {
        await using Screen screen = await ReviewAsync(ShopOrders.Holding(null, (ColdFlu, 2m)), OrderStanding.InProgress);

        await screen.Click("Delete order");
        RenderedDialog confirm = OpenDialog(screen, "order-confirm-question", "alertdialog", confirmNo(screen));
        Assert.Equal(confirm.Cancel, confirm.Autofocus);

        await screen.Click(confirm.Cancel.Single());
        Closed(screen);

        static string confirmNo(Screen screen) => Assert.Single(screen.Renderer.Dialogs(screen.Id)).Cancel.Single();
    }

    [Fact]
    public async Task Should_OpenTheQuantityPopoverAsADialogFocusedOnTheQuantity_When_ALowItemIsAdded()
    {
        TabletOrder order = ShopOrders.Holding(null, (ColdFlu, 2m));
        (Screen screen, _) = await OrderWithNoCallAsync(order, Carrying(new(2026, 9, 15), [Lozenges, Plasters]));
        await using Screen disposing = screen;
        await OpenLowTabAsync(screen);

        await screen.ClickLabelled($"Add to order: {Lozenges.Name}");
        RenderedDialog popover = OpenDialog(screen, "quantity-popover-heading", null, "Cancel");
        Assert.Equal(["#popover-quantity"], popover.Autofocus);

        await screen.Click("Cancel");
        Closed(screen);
    }

    [Fact]
    public async Task Should_OpenThePriceSheetAsADialogClosedByItsCloseButton_When_ThePriceMarkerIsTapped()
    {
        (Screen screen, _) = await OrderEntryAsync(null, PricedOrder(), null);
        await using Screen disposing = screen;

        await screen.ClickLabelled($"Price details for {Lozenges.Name}");
        RenderedDialog sheet = OpenDialog(screen, "price-sheet-heading", null, "✕");
        Assert.Empty(sheet.Autofocus);

        await screen.ClickLabelled("Close");
        Closed(screen);
    }
}
