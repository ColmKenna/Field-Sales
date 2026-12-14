using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

public sealed partial class NewOrderComponentTests
{
    private const string Prompt = "Not supplied — retired. Removed from the order. Let the customer know.";

    private static Task<Screen> RemovedAsync(SavedOrder saved, params SentRemoval?[] removals) =>
        saved.OpenAsync(configure: tablet =>
        {
            tablet.Connected = false;
            tablet.SentSummary = (_, order) => SentOrderText.For(
                new SentOrderStatus(order.Id, SnapshotOrderStatuses.Accepted, null, [], SyncedAt), order.Lines, Afternoon);
            for (int i = 0; i < removals.Length; i++)
                if (removals[i] is { } removal) tablet.SentRemovals.Add(saved.Order.Lines[i].Id, removal);
            tablet.Tell = (rep, id) => new(ToldContract.Schema, ToldContract.CurrentVersion, Guid.NewGuid(), ToldKind.Told,
                rep, id, ShopId, [.. tablet.SentRemovals.Where(pair => pair.Value.Told is null).Select(pair => pair.Key)], tablet.ToldAt);
        });

    private static SavedOrder TwoLines() => SentOrder(LineFor(ColdFlu, 2m), LineFor(Catalogue[0], 3m));

    [Fact] // S1, S2, S3
    public async Task Should_ShowTheExactNotSuppliedMessage_When_ALineWasRemovedAsUnavailable()
    {
        await using Screen screen = await RemovedAsync(SentOrder(), new SentRemoval("retired", null));
        Assert.Contains(Prompt, screen.Renderer.Text(screen.Id));
        Assert.Equal(["(i)", "Told them", "Close"], screen.Renderer.Buttons(screen.Id));
        Assert.Empty(screen.Tablet.Told);
    }

    [Fact] // S4, S5, S6
    public async Task Should_RestoreTheCustomerPrompt_When_TheRepUndoesToldThem()
    {
        SavedOrder saved = SentOrder();
        await using Screen screen = await RemovedAsync(saved, new SentRemoval("retired", null));
        await screen.Click("Told them");
        await screen.Until(() => screen.Renderer.Buttons(screen.Id).Contains("Undo"));

        Assert.Equal([saved.Order.Id], screen.Tablet.Told);
        Assert.Contains("Not supplied — retired. Removed from the order. Told 14:20", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Let the customer know", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Told them", screen.Renderer.Buttons(screen.Id));

        await screen.Click("Undo");
        await screen.Until(() => screen.Renderer.Buttons(screen.Id).Contains("Told them"));
        Assert.Equal([saved.Order.Id], screen.Tablet.Undone);
        Assert.Contains(Prompt, screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Undo", screen.Renderer.Buttons(screen.Id));
    }

    [Fact] // S7, S8
    public async Task Should_MarkBothRemovedLinesAsTold_When_TheRepTapsToldThemOnce()
    {
        SavedOrder saved = TwoLines();
        await using Screen screen = await RemovedAsync(saved, new("retired", null), new("no longer available", null));
        string text = screen.Renderer.Text(screen.Id);
        int second = text.IndexOf(Catalogue[0].Name, StringComparison.Ordinal);
        Assert.Contains(Prompt, text[..second]);
        Assert.Contains("Not supplied — no longer available. Removed from the order. Let the customer know.", text[second..]);
        Assert.Equal(["(i)", "Told them", "(i)", "Close"], screen.Renderer.Buttons(screen.Id));

        await screen.Click("Told them");
        await screen.Until(() => screen.Renderer.Buttons(screen.Id).Contains("Undo"));
        Assert.Equal([saved.Order.Id], screen.Tablet.Told);
        text = screen.Renderer.Text(screen.Id);
        Assert.Contains("retired. Removed from the order. Told 14:20", text);
        Assert.Contains("no longer available. Removed from the order. Told 14:20", text);
        Assert.DoesNotContain("Let the customer know", text);
    }

    [Fact] // S9
    public async Task Should_ShowTheRecordedToldTime_When_TheOrderWasAlreadyTold()
    {
        await using Screen screen = await RemovedAsync(SentOrder(), new SentRemoval("retired", "Told 09:15"));
        Assert.Contains("retired. Removed from the order. Told 09:15", screen.Renderer.Text(screen.Id));
        Assert.Equal(["(i)", "Close"], screen.Renderer.Buttons(screen.Id));
    }

    [Fact] // S10
    public async Task Should_PromptOnlyForTheNewRemoval_When_AnotherLineWasRemovedAfterTheCustomerWasTold()
    {
        await using Screen screen = await RemovedAsync(TwoLines(), new("discontinued", "Told 09:15"), new("retired", null));
        Assert.Equal(["(i)", "(i)", "Told them", "Close"], screen.Renderer.Buttons(screen.Id));
        Assert.Contains(Prompt, screen.Renderer.Text(screen.Id));
        await screen.Click("Told them");
        await screen.Until(() => screen.Renderer.Buttons(screen.Id).Contains("Undo"));
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("discontinued. Removed from the order. Told 09:15", text);
        Assert.Contains("retired. Removed from the order. Told 14:20", text);
    }

    [Fact] // S11
    public async Task Should_KeepSuppliedLinesUnchanged_When_AnOrderHasBothSuppliedAndRemovedLines()
    {
        SavedOrder saved = TwoLines();
        await using Screen original = await SentAsync(saved, SnapshotOrderStatuses.Accepted);
        await using Screen screen = await RemovedAsync(saved, null, new("retired", null));
        string before = original.Renderer.Text(original.Id);
        string after = screen.Renderer.Text(screen.Id);
        Assert.Equal(before[..before.IndexOf(Catalogue[0].Name, StringComparison.Ordinal)],
            after[..after.IndexOf(Catalogue[0].Name, StringComparison.Ordinal)]);
        Assert.Contains(Prompt, after);
    }
}
