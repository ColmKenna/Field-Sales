using FieldSales.Tablet.Core;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.JSInterop;

namespace FieldSales.Tablet.Components.Pages;

public partial class Sync
{
    private static readonly UnsentSection[] Sections = Enum.GetValues<UnsentSection>();

    private IReadOnlyList<UnsentView>? items;
    private (UnsentSection Section, UnsentView[] Entries)[] groupedItems = [];
    private UnsentView? reviewing;
    private UnsentView? deleting;
    private bool changing;
    private string? actionMessage;
    private string? listProblem;
    private long unsentVersion;

    private static string SectionName(UnsentSection section) => section switch
    {
        UnsentSection.NeedsAttention => "Needs Attention",
        UnsentSection.ReadyToSend => "Ready to Send",
        UnsentSection.InProgress => "In Progress",
        _ => "Other saved work"
    };

    /// <summary>The Unsent list as read, or why it couldn't be.</summary>
    private sealed record UnsentList(IReadOnlyList<UnsentView>? Items, string? Problem);

    // Read on a worker thread; ShowItems puts it on screen.
    private async Task<UnsentList> ReadItemsAsync(string repSubject)
    {
        try { return new(await Tablet.ReadUnsentViewsAsync(repSubject), null); }
        catch (Exception error) when (error is IOException or InvalidDataException or SqliteException or System.Text.Json.JsonException)
        {
            return new(null, "Your unsent items couldn't be opened. Your work is still saved on this tablet.");
        }
    }

    /// <summary>Shows a list read in session <paramref name="version"/>, closing any open review or delete.</summary>
    private void ShowItems(UnsentList list, long version)
    {
        reviewing = null; deleting = null;
        unsentVersion = version;
        (items, listProblem) = (list.Items, list.Problem);
        groupedItems = GroupItems(list.Items);
    }

    private static (UnsentSection Section, UnsentView[] Entries)[] GroupItems(IReadOnlyList<UnsentView>? source)
    {
        if (source is null) return [];
        List<UnsentView>[] buckets = new List<UnsentView>[Sections.Length];
        for (int i = 0; i < Sections.Length; i++) buckets[i] = [];
        for (int i = 0; i < source.Count; i++)
        {
            UnsentView view = source[i];
            int index = Array.IndexOf(Sections, view.Section);
            if (index >= 0) buckets[index].Add(view);
        }
        (UnsentSection, UnsentView[])[] result = new (UnsentSection, UnsentView[])[Sections.Length];
        for (int i = 0; i < Sections.Length; i++)
            result[i] = (Sections[i], buckets[i].Count == 0 ? [] : [.. buckets[i]]);
        return result;
    }

    private const string SyncHeadingId = "sync-heading";

    // Where focus goes after the next render: the review's heading when it opens, the item's control when it closes,
    // or the Sync heading if the item was deleted or is no longer in the list.
    private string? focusAfterRender;
    private string? focusFallbackAfterRender;

    private static string ReviewTrigger(UnsentView view) => $"unsent-open-{view.Item.Id:N}";

    private void OpenReview(UnsentView view)
    {
        if (busy || changing) return;
        reviewing = view;
        deleting = null;
        actionMessage = null;
        focusAfterRender = "review-heading";
        focusFallbackAfterRender = null;
    }

    private void CloseReview()
    {
        if (reviewing is { } closing)
        {
            bool stillPresent = items?.Any(view => view.Item.Id == closing.Item.Id) == true;
            focusAfterRender = stillPresent ? ReviewTrigger(closing) : SyncHeadingId;
            focusFallbackAfterRender = stillPresent ? SyncHeadingId : null;
        }
        reviewing = null;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (focusAfterRender is not { } target || disposed) return;
        string? fallback = focusFallbackAfterRender;
        focusAfterRender = null;
        focusFallbackAfterRender = null;
        if (fallback is null) await JS.InvokeVoidAsync("tabletFocus.to", target);
        else await JS.InvokeVoidAsync("tabletFocus.to", target, fallback);
    }

    private async Task ChangeWorkAsync(Guid id, bool delete)
    {
        if (busy || starting || changing || disposed || rep is null) return;
        // Buttons carry no authority: the app checks the rep/session, and the store checks the current item state.
        string capturedRep = rep;
        long version = unsentVersion;
        if (version != Tablet.SessionVersion) return;
        bool hadOpenItem = reviewing?.Item.Id == id || deleting?.Item.Id == id;
        changing = true; actionMessage = null;
        try
        {
            bool inProgress = !delete && reviewing is { Item.Rejection: null, Order.State: OrderState.InProgress }
                && reviewing.Item.Id == id;
            bool changed = inProgress ? await Tablet.MarkReviewedOrderReadyAsync(capturedRep, id, version)
                : await Tablet.ChangeRejectedWorkAsync(capturedRep, id, version, delete, confirmed: delete);
            if (disposed || version != Tablet.SessionVersion) return;
            (UnsentSummary? left, UnsentList list) = await ReadQueueAsync(capturedRep);
            if (disposed || version != Tablet.SessionVersion) return;
            ShowItems(list, version);
            if (delete || hadOpenItem)
            {
                UnsentView? remaining = list.Items?.FirstOrDefault(view => view.Item.Id == id);
                focusAfterRender = remaining is null ? SyncHeadingId : ReviewTrigger(remaining);
                focusFallbackAfterRender = remaining is null ? null : SyncHeadingId;
            }
            unsent = left;
            actionMessage = changed ? (delete ? "Item deleted." : "Ready to Send. It goes at your next Sync.")
                : "This item couldn't be changed. Open the list again to check it.";
            // A past Sync result no longer describes the queue after a rep action.
            Tablet.SyncNotices.Keep(capturedRep, version, null);
            ShowNotice();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or SqliteException)
        {
            if (!disposed && version == Tablet.SessionVersion)
                actionMessage = "The change couldn't be saved. Check the item before trying again.";
        }
        finally { changing = false; }
    }
}
