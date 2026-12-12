using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

internal sealed record ProductRetirementImpact(int StockedLocations, int RecentOrders, int OpenOrders, int WindowDays)
{
    public static async Task<ProductRetirementImpact> ReadAsync(OrderingDbContext db, Guid productId,
        DateTimeOffset now, int windowDays, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowDays);
        DateTimeOffset since = now.AddDays(-windowDays);
        int locations = await StockedLocationsAsync(db, productId, ct);

        // A line belongs to the original tablet body. EXISTS counts the order once even for repeated lines.
        // Read both buckets together so a transition at cut-off cannot count an order in both.
        IQueryable<Guid> containingProduct = db.Database.SqlQuery<Guid>($"""
            SELECT w.Id AS [Value] FROM ReceivedWork w
            WHERE w.Kind = 'Order' AND EXISTS (
                SELECT 1 FROM OPENJSON(w.Body, '$.lines')
                    WITH (ProductId uniqueidentifier '$.productId') AS line
                WHERE line.ProductId = {productId})
            """);
        var counts = await db.Orders
            .Where(order => order.Status == OrderLifecycleStatus.Pending || order.Status == OrderLifecycleStatus.Held
                || (order.Status == OrderLifecycleStatus.Accepted && order.AcceptedUtc >= since && order.AcceptedUtc <= now))
            .Where(order => containingProduct.Contains(order.Id))
            .GroupBy(order => order.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Status, row => row.Count, ct);

        return new(locations, counts.GetValueOrDefault(OrderLifecycleStatus.Accepted),
            counts.GetValueOrDefault(OrderLifecycleStatus.Pending) + counts.GetValueOrDefault(OrderLifecycleStatus.Held),
            windowDays);
    }

    private static async Task<int> StockedLocationsAsync(OrderingDbContext db, Guid productId, CancellationToken ct)
    {
        Guid[] checks = await LatestStockChecks.CallIdsAsync(db, ct);
        if (checks.Length == 0) return 0;

        // A follow-up can correct a count. Zero is a reading, but Not checked isn't (WI-056).
        var readings = await (from entry in db.CallStockEntries
                              where entry.ProductId == productId && entry.Count != null && checks.Contains(entry.CallId)
                              join call in db.Calls on entry.CallId equals call.Id
                              select new { call.LocationId, call.SavedAt, call.Id, entry.Count }).ToListAsync(ct);
        return readings.GroupBy(row => row.LocationId)
            .Count(group => group.OrderByDescending(row => row.SavedAt).ThenByDescending(row => row.Id).First().Count > 0);
    }
}
