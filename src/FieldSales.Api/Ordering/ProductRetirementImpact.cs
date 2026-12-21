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

        // Filter Orders on Status/AcceptedUtc first, then join ReceivedWork by PK and run OPENJSON only on those bounded rows.
        // EXISTS counts the order once even for repeated lines; read both buckets together so a cut-off transition can't double-count.
        OrderCounts counts = await db.Database.SqlQuery<OrderCounts>($"""
            SELECT
                COALESCE(SUM(CASE WHEN o.Status = 'Accepted' THEN 1 ELSE 0 END), 0) AS RecentOrders,
                COALESCE(SUM(CASE WHEN o.Status IN ('Pending', 'Held') THEN 1 ELSE 0 END), 0) AS OpenOrders
            FROM (
                SELECT Id, Status FROM Orders WHERE Status IN ('Pending', 'Held')
                UNION ALL
                SELECT Id, Status FROM Orders WHERE Status = 'Accepted' AND AcceptedUtc >= {since} AND AcceptedUtc <= {now}
            ) o
            INNER JOIN ReceivedWork w ON w.Id = o.Id
            WHERE w.Kind = 'Order'
              AND EXISTS (
                  SELECT 1 FROM OPENJSON(w.Body, '$.lines')
                      WITH (ProductId uniqueidentifier '$.productId') AS line
                  WHERE line.ProductId = {productId})
            """).SingleAsync(ct);

        return new(locations, counts.RecentOrders, counts.OpenOrders, windowDays);
    }

    private sealed record OrderCounts(int RecentOrders, int OpenOrders);

    private static async Task<int> StockedLocationsAsync(OrderingDbContext db, Guid productId, CancellationToken ct)
    {
        Guid[] candidateLocations = await (
            from entry in db.CallStockEntries.AsNoTracking()
            where entry.ProductId == productId && entry.Count > 0
            join call in db.Calls.AsNoTracking() on entry.CallId equals call.Id
            select call.LocationId)
            .Distinct()
            .ToArrayAsync(ct);
        if (candidateLocations.Length == 0) return 0;

        Guid[] checks = await LatestStockChecks.CallIdsAsync(db, ct, candidateLocations);
        if (checks.Length == 0) return 0;

        // A follow-up can correct a count. Zero is a reading, but Not checked isn't (WI-056).
        var readings = await (from entry in db.CallStockEntries.AsNoTracking()
                              where entry.ProductId == productId && entry.Count != null && checks.Contains(entry.CallId)
                              join call in db.Calls.AsNoTracking() on entry.CallId equals call.Id
                              select new { call.LocationId, call.SavedAt, call.Id, entry.Count }).ToListAsync(ct);
        return readings.GroupBy(row => row.LocationId)
            .Count(group => group.OrderByDescending(row => row.SavedAt).ThenByDescending(row => row.Id).First().Count > 0);
    }
}
