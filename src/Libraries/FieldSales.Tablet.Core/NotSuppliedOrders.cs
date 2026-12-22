using System.Globalization;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core;

/// <summary>A sent line removed at processing. A null told label means the shop still needs to know.</summary>
public sealed record SentRemoval(string Reason, string? Told);

/// <summary>A removed line the rep hasn't told the shop about yet.</summary>
public sealed record NotSuppliedLine(Guid LineId, string ProductName, string Reason);

/// <summary>An order the rep still has to tell its shop about (T-8.5.1). Only its untold lines are listed, so a line removed after the
/// rep told the shop comes back on its own while the earlier lines stay told (S15, EC-NEW-007).</summary>
/// <param name="OnThisTablet">Whether this tablet sent the order, so its sent order (T-08) can be opened here.</param>
public sealed record NotSuppliedOrder(Guid OrderId, Guid LocationId, string LocationName, DateOnly? TakenOn,
    IReadOnlyList<NotSuppliedLine> Lines, bool OnThisTablet = false)
{
    /// <summary>"Quinn's Centra · Order Tue 22 Sep" (WI-081 D9).</summary>
    public string Title => TakenOn is { } day
        ? $"{LocationName} · Order {day.ToString("ddd d MMM", CultureInfo.InvariantCulture)}" : $"{LocationName} · Order";

    /// <summary>The sent order on this tablet, or null when another tablet sent it.</summary>
    public string? Href => OnThisTablet ? $"/locations/{LocationId}/orders/{OrderId}" : null;
}

/// <summary>Home's "not supplied" prompt (T-8.5.1, REP-US-003 S8–S16): the rep's orders with removed lines they haven't told the shop
/// about, and the rep's told records.</summary>
/// <remarks>The snapshot says which lines were removed and whether the server has them as told. This tablet's own told records come
/// after it: the newest record naming a line decides it (WI-081 D7). They live in the work database, which a download never
/// rewrites, so a Told them made offline is never lost or overwritten before it uploads.</remarks>
public sealed class NotSuppliedOrders(RepWorkspace workspace, TimeProvider clock)
{
    /// <summary>The orders still to tell, oldest taken first.</summary>
    public IReadOnlyList<NotSuppliedOrder> Read()
    {
        IReadOnlyList<OrderWithRemovedLines> removed = ReadRemoved();
        if (removed.Count == 0) return [];
        UnsentStore unsent = new(workspace);
        IReadOnlyList<NotSuppliedOrder> orders = Untold(removed, unsent.ReadToldForOrders([.. removed.Select(order => order.OrderId)]));
        HashSet<Guid> sent = unsent.SentOrderIds([.. orders.Select(order => order.OrderId)]);
        return [.. orders.Select(order => order with { OnThisTablet = sent.Contains(order.OrderId) })];
    }

    /// <summary>Told them (S12): records every line on the order still untold as told now. Null when nothing on it is untold, for
    /// instance when a Call at the shop has just told them.</summary>
    public TabletTold? Tell(Guid orderId)
    {
        if (ReadRemoved().FirstOrDefault(order => order.OrderId == orderId) is not { } removed) return null;
        UnsentStore unsent = new(workspace);
        IReadOnlyList<NotSuppliedOrder> untold = Untold([removed], unsent.ReadToldForOrders([orderId]));
        if (untold.Count == 0)
            return null;
        NotSuppliedOrder order = untold[0];
        DateTimeOffset now = clock.GetUtcNow();
        TabletTold told = Told(order, now, null);
        unsent.SaveTold([told], now);
        return told;
    }

    /// <summary>Undo (S13): takes back a told record, so its lines count again. False when this tablet has no such told record.</summary>
    public bool Undo(TabletTold told)
    {
        DateTimeOffset now = clock.GetUtcNow();
        return new UnsentStore(workspace).UndoTold(told.Id, UndoOf(told, now), now);
    }

    /// <summary>"Told 14:20", in the tablet's time zone.</summary>
    public static string ToldText(TabletTold told, TimeProvider clock) => ToldText(told.RecordedUtc, clock);

    private static string ToldText(DateTimeOffset at, TimeProvider clock) =>
        $"Told {TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture)}";

    /// <summary>T-08 keeps previously told lines visible, including when a later removal needs attention.</summary>
    public IReadOnlyDictionary<Guid, SentRemoval> ForSentOrder(Guid orderId)
    {
        if (ReadRemoved().FirstOrDefault(order => order.OrderId == orderId) is not { } order)
            return new Dictionary<Guid, SentRemoval>();

        var newest = LatestTimes(new UnsentStore(workspace).ReadToldForOrders([orderId]));
        return order.Lines.ToDictionary(line => line.LineId, line =>
        {
            DateTimeOffset? at = newest.GetValueOrDefault((orderId, line.LineId), line.ToldUtc);
            return new SentRemoval(line.Reason, at is { } time ? ToldText(time, clock) : null);
        });
    }

    // A local Undo explicitly clears the time, even while the snapshot still says told.
    private static Dictionary<(Guid OrderId, Guid LineId), DateTimeOffset?> LatestTimes(IReadOnlyList<StoredTold> told)
    {
        Dictionary<(Guid, Guid), DateTimeOffset?> newest = [];
        foreach (StoredTold row in told)
            foreach (Guid line in row.Record.LineIds)
                newest[(row.Record.OrderId, line)] = row.Record.Kind == ToldKind.Undo ? null : row.Record.RecordedUtc;
        return newest;
    }

    /// <summary>The orders with at least one untold line: a line is told when the newest of <paramref name="told"/> naming it is a
    /// told record, untold when it is an undo, and as the snapshot says when none names it.</summary>
    internal static IReadOnlyList<NotSuppliedOrder> Untold(IReadOnlyList<OrderWithRemovedLines> removed, IReadOnlyList<StoredTold> told)
    {
        if (removed.Count == 0) return [];
        var newest = LatestTimes(told);
        List<NotSuppliedOrder> orders = [];
        foreach (OrderWithRemovedLines order in removed)
        {
            NotSuppliedLine[] untold = [.. order.Lines
                .Where(line => newest.GetValueOrDefault((order.OrderId, line.LineId), line.ToldUtc) is null)
                .Select(line => new NotSuppliedLine(line.LineId, line.ProductName, line.Reason))];
            if (untold.Length > 0) orders.Add(new(order.OrderId, order.LocationId, order.LocationName, order.TakenOn, untold));
        }
        return orders;
    }

    /// <summary>The told records a Call at this shop makes (S14): one per order there with untold lines, recorded at the Call's save.</summary>
    internal IReadOnlyList<TabletTold> ToldByCall(Guid locationId, Guid callId, DateTimeOffset savedUtc)
    {
        OrderWithRemovedLines[] removed = [.. ReadRemoved().Where(order => order.LocationId == locationId)];
        if (removed.Length == 0) return [];
        IReadOnlyList<StoredTold> told = new UnsentStore(workspace).ReadToldForOrders([.. removed.Select(order => order.OrderId)]);
        return [.. Untold(removed, told).Select(order => Told(order, savedUtc, callId))];
    }

    internal TabletTold Told(NotSuppliedOrder order, DateTimeOffset at, Guid? callId) =>
        new(ToldContract.Schema, ToldContract.CurrentVersion, Guid.NewGuid(), ToldKind.Told, workspace.RepSubject, order.OrderId,
            order.LocationId, [.. order.Lines.Select(line => line.LineId)], at, callId);

    internal static TabletTold UndoOf(TabletTold told, DateTimeOffset at) =>
        told with { Id = Guid.NewGuid(), Kind = ToldKind.Undo, RecordedUtc = at, CallId = null, Undoes = told.Id };

    // Opening the snapshot store creates its database, so a tablet with no downloaded day is answered without it.
    private IReadOnlyList<OrderWithRemovedLines> ReadRemoved() =>
        File.Exists(workspace.SnapshotPath) ? new SnapshotStore(workspace, clock).ReadRemovedLines() : [];
}
