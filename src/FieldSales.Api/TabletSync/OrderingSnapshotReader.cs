using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.TabletSync;

/// <summary>Reads the ordering and call-history sections for a Morning Snapshot.</summary>
public interface IOrderingSnapshotReader
{
    Task<SnapshotStockCheckLine[]> ReadLastStockChecksAsync(HashSet<Guid> shops, HashSet<Guid> included, CancellationToken ct);
    Task<SnapshotRecentOrderLine[]> ReadRecentOrdersAsync(HashSet<Guid> shops, HashSet<Guid> included, CancellationToken ct);
    Task<SnapshotLastCallLowLine[]> ReadLastCallLowLinesAsync(HashSet<Guid> shops, HashSet<Guid> included, CancellationToken ct);
    Task<(SnapshotSentOrder[] Sent, SnapshotOrderDespatch[] Despatches, SnapshotRemovedLine[] Removed)> ReadSentOrdersAsync(
        string repSubject, HashSet<Guid> shops, DateTimeOffset builtUtc, CancellationToken ct);
}

internal sealed class OrderingSnapshotReader(OrderingDbContext ordering, IOptions<TabletSnapshotOptions> options)
    : IOrderingSnapshotReader
{
    // T-7.5.1 (WI-075 D1): the status of the rep's own recent orders at their assigned Locations, the reason only for a rejected
    // one (never a hold note), and what the warehouse despatched of each line, per day. T-8.5.1 (WI-081 D6) adds the date each was
    // taken and the lines removed from the accepted ones.
    public async Task<(SnapshotSentOrder[] Sent, SnapshotOrderDespatch[] Despatches, SnapshotRemovedLine[] Removed)> ReadSentOrdersAsync(
        string repSubject, HashSet<Guid> shops, DateTimeOffset builtUtc, CancellationToken ct)
    {
        Guid[] locationIds = [.. shops];
        DateTimeOffset since = builtUtc.AddDays(-options.Value.SentOrderDays);
        var orders = await ordering.Orders.AsNoTracking()
            .Where(order => order.CapturingRep == repSubject && order.ReceivedUtc >= since && locationIds.Contains(order.LocationId))
            .Select(order => new { order.Id, order.LocationId, order.Status, order.RejectionReason, order.TakenOn })
            .ToArrayAsync(ct);
        Guid[] accepted = [.. orders.Where(order => order.Status == OrderLifecycleStatus.Accepted).Select(order => order.Id)];
        var despatched = await (from line in ordering.DespatchLines.AsNoTracking()
                                join despatch in ordering.Despatches on new { line.OrderId, line.Number } equals new { despatch.OrderId, despatch.Number }
                                where accepted.Contains(line.OrderId)
                                group line by new { line.OrderId, line.LineId, despatch.DespatchedOn } into day
                                select new { day.Key.OrderId, day.Key.LineId, day.Key.DespatchedOn, Quantity = day.Sum(line => line.Quantity) })
            .ToArrayAsync(ct);
        return ([.. orders.OrderBy(order => order.Id).Select(order => new SnapshotSentOrder(order.Id, order.LocationId, Status(order.Status),
                order.Status == OrderLifecycleStatus.Rejected ? order.RejectionReason : null, order.TakenOn))],
            [.. despatched.OrderBy(row => row.OrderId).ThenBy(row => row.LineId).ThenBy(row => row.DespatchedOn)
                .Select(row => new SnapshotOrderDespatch(row.OrderId, row.LineId, row.DespatchedOn, row.Quantity))],
            await ReadRemovedLinesAsync(accepted, ct));
    }

    // The gaps each Location's most recent Call left (T-5.1.5): its Low products minus every product on any order at that
    // Location taken on or after the Call's date, whatever the order's status ("any order since the date", WI-053).
    public async Task<SnapshotLastCallLowLine[]> ReadLastCallLowLinesAsync(HashSet<Guid> shops, HashSet<Guid> included,
        CancellationToken ct)
    {
        Guid[] locationIds = [.. shops];
        // The most recent Call by the date it was made, then when it was saved; any channel, whoever recorded it.
        Guid[] lastCallIds = await ordering.Calls.AsNoTracking()
            .Where(call => locationIds.Contains(call.LocationId))
            .GroupBy(call => call.LocationId)
            .Select(group => group.OrderByDescending(call => call.CalledOn).ThenByDescending(call => call.SavedAt)
                .ThenByDescending(call => call.Id).Select(call => call.Id).First())
            .ToArrayAsync(ct);
        var low = await (from entry in ordering.CallStockEntries.AsNoTracking()
                         where lastCallIds.Contains(entry.CallId) && entry.Low
                         join call in ordering.Calls on entry.CallId equals call.Id
                         select new { call.LocationId, CallId = call.Id, call.CalledOn, entry.ProductId }).ToArrayAsync(ct);
        low = [.. low.Where(line => included.Contains(line.ProductId))];
        if (low.Length == 0) return [];
        Guid[] gapCallIds = [.. low.Select(line => line.CallId).Distinct()];
        Guid[] orderIds = await (from order in ordering.Orders.AsNoTracking()
                                 join call in ordering.Calls on order.LocationId equals call.LocationId
                                 where gapCallIds.Contains(call.Id) && order.TakenOn >= call.CalledOn
                                 select order.Id).Distinct().ToArrayAsync(ct);
        // An order's lines stay in its received body, as accepted from the tablet.
        string[] bodies = await ordering.ReceivedWork.AsNoTracking().Where(item => orderIds.Contains(item.Id))
            .Select(item => item.Body).ToArrayAsync(ct);
        HashSet<(Guid LocationId, Guid ProductId)> ordered = [.. bodies
            .Select(DeserializeOrder)
            .SelectMany(order => order.Lines.Select(line => (order.LocationId, line.ProductId)))];
        return [.. low.Where(line => !ordered.Contains((line.LocationId, line.ProductId)))
            .Select(line => new SnapshotLastCallLowLine(line.LocationId, line.CallId, line.CalledOn, line.ProductId))
            .Distinct()
            .OrderBy(line => line.LocationId).ThenBy(line => line.ProductId)];
    }

    // Each Location's last Stock Check: its newest In-person Call with stock entries that isn't a follow-up, whoever recorded it,
    // joined by the products on its follow-ups and theirs, at the same Location (T-5.7.1 D5). A follow-up never becomes the last
    // check itself. Received Calls never change and a Call's entries are stored with it, so a plain read sees whole Stock Checks.
    public async Task<SnapshotStockCheckLine[]> ReadLastStockChecksAsync(HashSet<Guid> shops, HashSet<Guid> included,
        CancellationToken ct)
    {
        Guid[] callIds = await LatestStockChecks.CallIdsAsync(ordering, ct, [.. shops]);
        var lines = await (from entry in ordering.CallStockEntries.AsNoTracking()
                           where callIds.Contains(entry.CallId)
                           join call in ordering.Calls on entry.CallId equals call.Id
                           select new { call.LocationId, entry.ProductId }).ToArrayAsync(ct);
        return [.. lines.Where(line => included.Contains(line.ProductId))
            .Select(line => new SnapshotStockCheckLine(line.LocationId, line.ProductId))
            .Distinct()
            .OrderBy(line => line.LocationId).ThenBy(line => line.ProductId)];
    }

    // The products on each Location's most recent Accepted Orders, once per Location. Pending orders never count.
    public async Task<SnapshotRecentOrderLine[]> ReadRecentOrdersAsync(HashSet<Guid> shops, HashSet<Guid> included,
        CancellationToken ct)
    {
        if (shops.Count == 0) return [];
        int count = options.Value.SuggestedListOrderCount;
        string locations = JsonSerializer.Serialize(shops);
        string accepted = nameof(OrderLifecycleStatus.Accepted);
        // Each Location's `count` newest Accepted orders (by date taken, then received, then id), read with their received bodies.
        // TOP per Location seeks the (LocationId, Status, TakenOn, ReceivedUtc) index backwards, so the work stays bounded by the
        // Suggested List's order count however many orders a Location has.
        RecentOrder[] received = await ordering.Database.SqlQuery<RecentOrder>($"""
            SELECT [o].[Id], [o].[TakenOn], [o].[ReceivedUtc], [w].[Body]
            FROM OPENJSON({locations}) WITH ([LocationId] uniqueidentifier '$') AS [l]
            CROSS APPLY (
                SELECT TOP ({count}) [x].[Id], [x].[TakenOn], [x].[ReceivedUtc]
                FROM [Orders] AS [x]
                WHERE [x].[LocationId] = [l].[LocationId] AND [x].[Status] = {accepted}
                ORDER BY [x].[TakenOn] DESC, [x].[ReceivedUtc] DESC, [x].[Id] DESC) AS [o]
            INNER JOIN [ReceivedWork] AS [w] ON [w].[Id] = [o].[Id]
            """).ToArrayAsync(ct);
        // An order's lines stay in its received body, as accepted from the tablet. Newest first (by date taken, then received), so
        // each product's quantities (1.5, T-5.1.6) list the most recent order first.
        var lines = received.OrderByDescending(order => order.TakenOn).ThenByDescending(order => order.ReceivedUtc)
            .ThenByDescending(order => order.Id)
            .Select(order => DeserializeOrder(order.Body))
            .SelectMany(order => order.Lines
                .GroupBy(line => (line.ProductId, line.Unit))
                .Select(same => (order.LocationId, same.Key.ProductId, Quantity: new SnapshotOrderedQuantity(same.Sum(line => line.Quantity), same.Key.Unit))))
            .Where(line => shops.Contains(line.LocationId) && included.Contains(line.ProductId));
        return [.. lines.GroupBy(line => (line.LocationId, line.ProductId))
            .Select(product => new SnapshotRecentOrderLine(product.Key.LocationId, product.Key.ProductId,
                [.. product.Select(line => line.Quantity)]))
            .OrderBy(line => line.LocationId).ThenBy(line => line.ProductId)];
    }

    internal static TabletOrder DeserializeOrder(string body) =>
        JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)!;

    // The lines removed from these accepted orders, each order's in the order they were captured, named as they were captured.
    private async Task<SnapshotRemovedLine[]> ReadRemovedLinesAsync(Guid[] accepted, CancellationToken ct)
    {
        var removed = await ordering.OrderRemovedLines.AsNoTracking().Where(line => accepted.Contains(line.OrderId))
            .Select(line => new { line.OrderId, line.LineId, line.ReasonText, line.RemovedUtc, line.ToldUtc }).ToArrayAsync(ct);
        if (removed.Length == 0) return [];
        Guid[] orderIds = [.. removed.Select(line => line.OrderId).Distinct()];
        var bodies = await ordering.ReceivedWork.AsNoTracking().Where(item => orderIds.Contains(item.Id))
            .Select(item => new { item.Id, item.Body }).ToArrayAsync(ct);
        // An order received before line ids were checked can repeat one; its first line is the one that was removed.
        Dictionary<(Guid OrderId, Guid LineId), (int Position, string Name)> captured = [];
        foreach (var body in bodies)
        {
            IReadOnlyList<OrderLine> lines = DeserializeOrder(body.Body).Lines;
            for (int position = 0; position < lines.Count; position++)
                captured.TryAdd((body.Id, lines[position].Id), (position, lines[position].ProductName));
        }
        return [.. removed.Select(line => (Line: line, Captured: captured[(line.OrderId, line.LineId)]))
            .OrderBy(row => row.Line.OrderId).ThenBy(row => row.Captured.Position)
            .Select(row => new SnapshotRemovedLine(row.Line.OrderId, row.Line.LineId, row.Captured.Name, row.Line.ReasonText,
                row.Line.RemovedUtc, row.Line.ToldUtc))];
    }

    private static string Status(OrderLifecycleStatus status) => status switch
    {
        OrderLifecycleStatus.Pending => SnapshotOrderStatuses.Pending,
        OrderLifecycleStatus.Held => SnapshotOrderStatuses.Held,
        OrderLifecycleStatus.Accepted => SnapshotOrderStatuses.Accepted,
        OrderLifecycleStatus.Rejected => SnapshotOrderStatuses.Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Not an order status.")
    };

    private sealed class RecentOrder
    {
        public Guid Id { get; init; }
        public DateOnly TakenOn { get; init; }
        public DateTimeOffset ReceivedUtc { get; init; }
        public string Body { get; init; } = "";
    }
}
