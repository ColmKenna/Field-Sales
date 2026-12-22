using FieldSales.Ordering.Contracts;
using FieldSales.Tablet.Components.Pages;
using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

public sealed partial class TabletSessionScreenTests
{
    [Fact]
    public async Task Should_RenderIdenticalUnsentGroupsAcrossProgressTicksAndUpdateAfterSync()
    {
        UnsentView rejected = WaitingItem();
        UnsentView readyOrder = rejected with { Item = rejected.Item with { Id = Guid.NewGuid(), Rejection = null } };
        UnsentView readyCall = WaitingItem(UnsentKind.Call) with
        {
            Item = WaitingItem(UnsentKind.Call).Item with { Id = Guid.NewGuid(), Rejection = null }
        };
        UnsentView inProgress = readyOrder with
        {
            Item = readyOrder.Item with { Id = Guid.NewGuid(), Json = """{"state":"InProgress"}""" },
            Order = readyOrder.Order! with { State = OrderState.InProgress }
        };
        UnsentView other = new(
            new UnsentItem(Guid.NewGuid(), UnsentKind.ScheduleChange, DateTimeOffset.Parse("2026-10-31T08:00:00Z"), "{}"),
            "Murphy's Pharmacy", null, null);

        TaskCompletionSource<SyncOutcome> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<UnsentView> currentViews = [inProgress, other, readyOrder, rejected, readyCall];
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.ReadViews = _ => currentViews;
        screen.Tablet.ReadSummary = _ => new(currentViews.Count, 1, 2, 1);
        screen.Tablet.CountWaiting = _ => 2;
        screen.Tablet.SyncWork = (_, _) => pending.Task;

        await screen.Open(new());
        string initial = screen.Renderer.Text(screen.Id);
        Assert.Contains("Needs Attention (1)", initial);
        Assert.Contains("Ready to Send (2)", initial);
        Assert.Contains("In Progress (1)", initial);
        Assert.Contains("Other saved work (1)", initial);

        Task syncing = screen.Click("Sync now");
        await screen.Until(() => screen.Tablet.Progress is not null);

        for (int tick = 1; tick <= 3; tick++)
        {
            int currentTick = tick;
            screen.Tablet.Progress!.Report(new(currentTick, 3));
            await screen.Until(() => screen.Renderer.Text(screen.Id).Contains($"Sending {currentTick} of 3…"));

            string text = screen.Renderer.Text(screen.Id);
            Assert.Contains("Needs Attention (1)", text);
            Assert.Contains("Ready to Send (2)", text);
            Assert.Contains("In Progress (1)", text);
            Assert.Contains("Other saved work (1)", text);
        }

        // After Sync finishes with fewer remaining items, ShowItems rebuilds the grouped sections.
        currentViews = [inProgress];
        screen.Tablet.ReadSummary = _ => new(1, 1, 0, 0);
        pending.SetResult(new(SyncStatus.Completed, "Last synced 10:15", null) { Upload = new(3, 2, UploadStop.ConnectionLost) });
        await syncing;

        string after = screen.Renderer.Text(screen.Id);
        Assert.Contains("Needs Attention (0)", after);
        Assert.Contains("Ready to Send (0)", after);
        Assert.Contains("In Progress (1)", after);
        Assert.DoesNotContain("Other saved work", after);
    }
}
