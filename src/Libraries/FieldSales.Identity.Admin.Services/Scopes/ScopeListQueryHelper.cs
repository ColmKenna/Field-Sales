using Duende.IdentityServer.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.Scopes;

internal static class ScopeListQueryHelper
{
    public static string? BuildLikePattern(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return null;

        string? escaped = LikeExtensions.EscapeLikePattern(filter.Trim());
        return $"%{escaped}%";
    }

    public static IQueryable<ApiScope> ApplyNameFilter(IQueryable<ApiScope> query, string? filter)
    {
        string? pattern = BuildLikePattern(filter);
        return pattern is null
            ? query
            : query.Where(s =>
                EF.Functions.Like(s.Name, pattern) ||
                (s.DisplayName != null && EF.Functions.Like(s.DisplayName, pattern)));
    }

    public static IQueryable<IdentityResource> ApplyNameFilter(IQueryable<IdentityResource> query, string? filter)
    {
        string? pattern = BuildLikePattern(filter);
        return pattern is null
            ? query
            : query.Where(r =>
                EF.Functions.Like(r.Name, pattern) ||
                (r.DisplayName != null && EF.Functions.Like(r.DisplayName, pattern)));
    }

    public static async Task HydrateClientReferenceCountsAsync<TItem>(
        IReadOnlyList<TItem> items,
        IScopeUsageService scopeUsageService,
        Func<TItem, string> getName,
        Action<TItem, int> setCount,
        CancellationToken cancellationToken)
    {
        var scopeNames = ScopeSet.FromStrings(items.Select(getName));
        ScopeUsageCounts referenceCounts =
            await scopeUsageService.GetClientReferenceCountsAsync(scopeNames, cancellationToken);

        foreach (TItem item in items)
            setCount(item, referenceCounts[ScopeName.Create(getName(item))]);
    }
}
