using FieldSales.Calls.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>Each location's latest in-person stock check and its same-location follow-ups (WI-056).</summary>
internal static class LatestStockChecks
{
    public static async Task<Guid[]> CallIdsAsync(OrderingDbContext ordering, CancellationToken ct, Guid[]? locationIds = null)
    {
        IQueryable<ReceivedCall> calls = ordering.Calls.AsNoTracking();
        if (locationIds != null)
            calls = calls.Where(call => locationIds.Contains(call.LocationId));

        Dictionary<Guid, Guid> checks = await calls
            .Where(call => call.Channel == CallChannel.InPerson && call.FollowUpOf == null
                && call.StockEntries.Any())
            .GroupBy(call => call.LocationId)
            .Select(group => group.OrderByDescending(call => call.SavedAt).ThenByDescending(call => call.Id)
                .Select(call => new { call.Id, call.LocationId }).First())
            .ToDictionaryAsync(call => call.Id, call => call.LocationId, ct);
        // Follow the links outward, one generation at a time; a Call already in a check is never visited again.
        Guid[] frontier = [.. checks.Keys];
        while (frontier.Length > 0)
        {
            var followUps = await ordering.Calls.AsNoTracking()
                .Where(call => call.FollowUpOf != null && frontier.Contains(call.FollowUpOf.Value))
                .Select(call => new { call.Id, call.LocationId, Original = call.FollowUpOf!.Value }).ToArrayAsync(ct);
            frontier = [.. followUps
                .Where(call => checks[call.Original] == call.LocationId && checks.TryAdd(call.Id, call.LocationId))
                .Select(call => call.Id)];
        }
        return [.. checks.Keys];
    }
}
