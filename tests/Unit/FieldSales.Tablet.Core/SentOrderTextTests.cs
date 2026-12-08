using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-075 (T-7.5.1, US-014 S1, S4, S4b; BR-NEW-007; T8.1): a sent order's status line, dated only when the last Sync was
/// before today in Ireland, a rejected order's reason, and each line's despatch.</summary>
[Trait("Category", "Unit")]
public sealed class SentOrderTextTests
{
    private static readonly OrderSnapshotRef Morning = new("1.7", new DateTimeOffset(2026, 10, 12, 6, 30, 0, TimeSpan.Zero));
    private static readonly OrderLine Spf30 = Line("SPF30 Sun Lotion 200ml", 36m);
    private static readonly OrderLine Aftersun = Line("Aftersun Gel 200ml", 24m);
    // Synced 07:42 Irish time on Tue 13 Oct; "now" is 14:00 the same day, or the next day.
    private static readonly DateTimeOffset Synced = new(2026, 10, 13, 6, 42, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SameDay = new(2026, 10, 13, 13, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NextDay = new(2026, 10, 14, 13, 0, 0, TimeSpan.Zero);

    private static OrderLine Line(string name, decimal quantity) => new(Guid.NewGuid(), Guid.NewGuid(), name[..5], name, quantity, "Each",
        new(9.99m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, []), Morning);

    private static SentOrderStatus Status(string status, string? reason = null, params SnapshotOrderDespatch[] despatches) =>
        new(Guid.NewGuid(), status, reason, despatches, Synced);

    private static SentOrderSummary Read(SentOrderStatus status, DateTimeOffset now) => SentOrderText.For(status, [Spf30, Aftersun], now);

    private static SnapshotOrderDespatch Sent(OrderLine line, int day, decimal quantity) => new(Guid.Empty, line.Id, new DateOnly(2026, 10, day), quantity);

    [Fact] // S1
    public void Should_ReadPending_When_TheLastSyncWasToday() =>
        Assert.Equal(("Pending", null), (Read(Status(SnapshotOrderStatuses.Pending), SameDay).Headline, Read(Status(SnapshotOrderStatuses.Pending), SameDay).Reason));

    [Fact] // S1, BR-NEW-007
    public void Should_ReadPendingAsOfMon21Sep_When_TheLastSyncWasBeforeToday()
    {
        SentOrderStatus monday = Status(SnapshotOrderStatuses.Pending) with { SyncedUtc = new(2026, 9, 21, 6, 42, 0, TimeSpan.Zero) };

        Assert.Equal("Pending — as of Mon 21 Sep", Read(monday, SameDay).Headline);
        Assert.Equal("Pending — as of Tue 13 Oct", Read(Status(SnapshotOrderStatuses.Pending), NextDay).Headline);
    }

    [Fact] // In Ireland's day: 23:30 UTC on 12 Oct is already 13 Oct in Irish summer time, so a sync then is "today" on the 13th.
    public void Should_NotDateTheStatus_When_TheSyncWasEarlierTheSameIrishDay()
    {
        SentOrderStatus lateSync = Status(SnapshotOrderStatuses.Pending) with { SyncedUtc = new(2026, 10, 12, 23, 30, 0, TimeSpan.Zero) };

        Assert.Equal("Pending", Read(lateSync, SameDay).Headline);
    }

    [Fact] // HO-US-006: never the internal note, which the snapshot doesn't carry
    public void Should_ReadOnHoldWellBeInTouch_When_TheOrderIsHeld() =>
        Assert.Equal(("On hold — we'll be in touch", (string?)null), (Read(Status(SnapshotOrderStatuses.Held), SameDay).Headline, Read(Status(SnapshotOrderStatuses.Held), SameDay).Reason));

    [Fact] // S4, D5
    public void Should_ReadRejectedWithTheReasonBelow_When_RejectedWithAccountOnHold()
    {
        SentOrderStatus rejected = Status(SnapshotOrderStatuses.Rejected, "Account on hold");

        Assert.Equal(("Rejected", "Account on hold"), (Read(rejected, SameDay).Headline, Read(rejected, SameDay).Reason));
        Assert.Equal(("Rejected — as of Tue 13 Oct", "Account on hold"), (Read(rejected, NextDay).Headline, Read(rejected, NextDay).Reason));
    }

    [Fact] // S4b and T-05's "sent in full"
    public void Should_ReadAcceptedPartlyOrSentInFull_When_DespatchesExist()
    {
        Assert.Equal("Accepted", Read(Status(SnapshotOrderStatuses.Accepted), SameDay).Headline);
        Assert.Equal("Accepted, partly sent", Read(Status(SnapshotOrderStatuses.Accepted, null, Sent(Spf30, 12, 24m)), SameDay).Headline);
        Assert.Equal("Accepted, sent in full",
            Read(Status(SnapshotOrderStatuses.Accepted, null, Sent(Spf30, 12, 36m), Sent(Aftersun, 12, 24m)), SameDay).Headline);
        Assert.Equal("Accepted, partly sent — as of Tue 13 Oct", Read(Status(SnapshotOrderStatuses.Accepted, null, Sent(Spf30, 12, 24m)), NextDay).Headline);
    }

    [Fact] // S4b, D4
    public void Should_Read24SentToCustomer12Oct12Outstanding_When_24Of36WereDespatched()
    {
        SentOrderSummary summary = Read(Status(SnapshotOrderStatuses.Accepted, null, Sent(Spf30, 12, 24m), Sent(Aftersun, 12, 24m)), NextDay);

        Assert.Equal("24 sent to customer 12 Oct · 12 outstanding", summary.Lines[Spf30.Id]);
        Assert.Equal("24 sent to customer 12 Oct", summary.Lines[Aftersun.Id]); // Never dated "as of": the status line governs (T8.1).
    }

    [Fact] // D4: several goes, oldest first; nothing until something has gone
    public void Should_ListEachDespatchOldestFirst_When_ALineWentInSeveralGoes()
    {
        SentOrderSummary summary = Read(Status(SnapshotOrderStatuses.Accepted, null, Sent(Spf30, 12, 12m), Sent(Spf30, 10, 12m)), SameDay);

        Assert.Equal("12 sent to customer 10 Oct · 12 sent to customer 12 Oct · 12 outstanding", summary.Lines[Spf30.Id]);
        Assert.False(summary.Lines.ContainsKey(Aftersun.Id));
    }

    [Fact]
    public void Should_GiveTheUnit_When_TheLineIsMeasured()
    {
        OrderLine tea = Line("Loose Herbal Tea", 2.5m) with { Unit = "kg" };

        Assert.Equal("1.5 kg sent to customer 12 Oct · 1 kg outstanding", SentOrderText.Line(tea, [Sent(tea, 12, 1.5m)]));
    }
}
