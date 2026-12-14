using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Components.Shared;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WI-075 (T-7.5.1, T-08): a sent order shows its last known status from the downloaded day, read-only, with Open on website
/// in its offline and online states. The wording itself is covered by SentOrderTextTests.</summary>
public sealed partial class NewOrderComponentTests
{
    // Synced at 07:42 on Tue 13 Oct; the screen is opened at 14:00 the same day unless a test says otherwise.
    private static readonly DateTimeOffset SyncedAt = new(2026, 10, 13, 6, 42, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Afternoon = new(2026, 10, 13, 13, 0, 0, TimeSpan.Zero);

    private static async Task<Screen> SentAsync(SavedOrder saved, string status, string? reason = null, bool connected = false,
        DateTimeOffset? now = null, params (int Day, decimal Quantity)[] despatched)
    {
        SnapshotOrderDespatch[] rows = [.. despatched.Select(sent => new SnapshotOrderDespatch(saved.Order.Id, saved.Order.Lines[0].Id,
            new DateOnly(2026, 10, sent.Day), sent.Quantity))];
        Screen screen = await saved.OpenAsync(configure: tablet =>
        {
            tablet.Connected = connected;
            tablet.SentSummary = (_, order) => SentOrderText.For(new SentOrderStatus(order.Id, status, reason, rows, SyncedAt), order.Lines, now ?? Afternoon);
        });
        return screen;
    }

    private static SavedOrder SentOrder(params OrderLine[] lines) =>
        new(OrderState.ReadyToSend, lines.Length == 0 ? [LineFor(ColdFlu, 36m)] : lines) { Standing = OrderStanding.Sent, SentUtc = SyncedAt.AddDays(-1) };

    [Fact] // S1, criterion 7
    public async Task Should_ShowPendingWithReadOnlyLines_When_ASentOrderIsOpened()
    {
        await using Screen screen = await SentAsync(SentOrder(), SnapshotOrderStatuses.Pending);
        string text = screen.Renderer.Text(screen.Id);

        Assert.Contains("Pending", text);
        Assert.DoesNotContain("as of", text);
        Assert.Contains("Cold & Flu Relief 16s", text);
        Assert.Equal(["(i)", "Close"], screen.Renderer.Buttons(screen.Id)); // No change, reopen or delete; Open on website is disabled.
        Assert.DoesNotContain("product-search", screen.Renderer.AttributeValues(screen.Id, "id"));
    }

    [Fact] // S1, BR-NEW-007: the next day, the status line carries the sync's date
    public async Task Should_DateTheStatus_When_TheLastSyncWasBeforeToday()
    {
        await using Screen screen = await SentAsync(SentOrder(), SnapshotOrderStatuses.Pending, now: Afternoon.AddDays(1));

        Assert.Contains("Pending — as of Tue 13 Oct", screen.Renderer.Text(screen.Id));
    }

    [Fact] // WI-082 C6
    public async Task Should_KeepOrdinaryLinesUnchanged_When_NoLinesWereRemoved()
    {
        SavedOrder saved = SentOrder();
        await using Screen screen = await SentAsync(saved, SnapshotOrderStatuses.Accepted);
        string text = screen.Renderer.Text(screen.Id);

        Assert.Contains(saved.Order.Lines[0].ProductName, text);
        Assert.DoesNotContain("Not supplied", text);
        Assert.DoesNotContain("Told them", screen.Renderer.Buttons(screen.Id));
        Assert.DoesNotContain("Undo", screen.Renderer.Buttons(screen.Id));
    }

    [Fact] // S4
    public async Task Should_ShowRejectedAndTheReason_When_TheOrderWasRejected()
    {
        await using Screen screen = await SentAsync(SentOrder(), SnapshotOrderStatuses.Rejected, "Account on hold");
        string text = screen.Renderer.Text(screen.Id);

        Assert.Contains("Rejected", text);
        Assert.Contains("Account on hold", text);
    }

    [Fact] // HO-US-006
    public async Task Should_ShowOnHoldWithoutTheNote_When_TheOrderIsHeld()
    {
        await using Screen screen = await SentAsync(SentOrder(), SnapshotOrderStatuses.Held);

        Assert.Contains("On hold — we'll be in touch", screen.Renderer.Text(screen.Id));
    }

    [Fact] // S4b
    public async Task Should_ShowPartlySentAndEachLinesDespatch_When_Accepted24Of36()
    {
        await using Screen screen = await SentAsync(SentOrder(), SnapshotOrderStatuses.Accepted, despatched: (12, 24m));
        string text = screen.Renderer.Text(screen.Id);

        Assert.Contains("Accepted, partly sent", text);
        Assert.Contains("24 sent to customer 12 Oct · 12 outstanding", text);
    }

    [Fact] // D7
    public async Task Should_SayItsStatusComesWithTheNextSync_When_TheSnapshotHasNoStatusForIt()
    {
        SavedOrder saved = SentOrder();
        await using Screen screen = await saved.OpenAsync(configure: tablet => tablet.SentSummary = (_, _) => null);

        Assert.Contains(NewOrder.NextSync, screen.Renderer.Text(screen.Id));
        Assert.Contains("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, SentItemPanel.OpenOnWebsite));
    }

    [Theory] // S3, D8
    [InlineData(false, SentItemPanel.NeedsAConnection)]
    [InlineData(true, SentItemPanel.NotOnWebsiteYet)]
    public async Task Should_DisableOpenOnWebsiteWithItsReason_When_OfflineOrOnline(bool connected, string reason)
    {
        await using Screen screen = await SentAsync(SentOrder(), SnapshotOrderStatuses.Pending, connected: connected);

        Assert.Contains("disabled", screen.Renderer.AttributeNamesOnButton(screen.Id, SentItemPanel.OpenOnWebsite));
        Assert.Contains(reason, screen.Renderer.Text(screen.Id));
    }
}
