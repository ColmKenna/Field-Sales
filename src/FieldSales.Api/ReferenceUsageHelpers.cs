using System.Linq.Expressions;
using FieldSales.ReferenceData;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api;

internal static class ReferenceUsageQueries
{
    public static Task<IReadOnlyDictionary<Guid, ReferenceCount>> CountByIdAsync(
        this IQueryable<Guid> keys, IReadOnlyList<Guid> ids,
        string sourceKey, string singularLabel, string pluralLabel, CancellationToken cancellationToken) =>
        keys.CountByIdAsync(id => id, ids, sourceKey, singularLabel, pluralLabel, cancellationToken);

    public static async Task<IReadOnlyDictionary<Guid, ReferenceCount>> CountByIdAsync<TItem>(
        this IQueryable<TItem> query, Expression<Func<TItem, Guid>> keySelector, IReadOnlyList<Guid> ids,
        string sourceKey, string singularLabel, string pluralLabel, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return new Dictionary<Guid, ReferenceCount>();
        Dictionary<Guid, long> counts = await query.GroupBy(keySelector)
            .Select(group => new { Id = group.Key, Count = group.LongCount() })
            .ToDictionaryAsync(row => row.Id, row => row.Count, cancellationToken);
        return ids.Distinct().ToDictionary(id => id,
            id => new ReferenceCount(sourceKey, singularLabel, pluralLabel, counts.GetValueOrDefault(id)));
    }
}

internal sealed class ForeignKeyUsageSource<TEntity> : IReferenceUsageSource
    where TEntity : class
{
    private readonly Func<IQueryable<Guid>> keys;
    private readonly string supportedListKey;
    private readonly string singularLabel;
    private readonly string pluralLabel;

    public ForeignKeyUsageSource(Func<IQueryable<TEntity>> entities, Expression<Func<TEntity, Guid>> keySelector,
        string sourceKey, string supportedListKey, string singularLabel, string pluralLabel)
        : this(() => entities().Select(keySelector), sourceKey, supportedListKey, singularLabel, pluralLabel) { }

    public ForeignKeyUsageSource(Func<IQueryable<TEntity>> entities, Expression<Func<TEntity, Guid?>> keySelector,
        string sourceKey, string supportedListKey, string singularLabel, string pluralLabel)
        : this(() => entities().Select(keySelector).Where(id => id != null).Select(id => id!.Value),
            sourceKey, supportedListKey, singularLabel, pluralLabel) { }

    private ForeignKeyUsageSource(Func<IQueryable<Guid>> keys, string sourceKey, string supportedListKey,
        string singularLabel, string pluralLabel)
    {
        this.keys = keys;
        SourceKey = sourceKey;
        this.supportedListKey = supportedListKey;
        this.singularLabel = singularLabel;
        this.pluralLabel = pluralLabel;
    }

    public string SourceKey { get; }
    public bool Supports(string listKey) => listKey == supportedListKey;

    public async Task<ReferenceCount> CountAsync(ReferenceItemKey item, CancellationToken cancellationToken) =>
        new(SourceKey, singularLabel, pluralLabel,
            await keys().LongCountAsync(id => id == item.ItemId, cancellationToken));

    public Task<IReadOnlyDictionary<Guid, ReferenceCount>> CountManyAsync(string listKey,
        IReadOnlyList<Guid> ids, CancellationToken cancellationToken) =>
        keys().Where(id => ids.Contains(id))
            .CountByIdAsync(ids, SourceKey, singularLabel, pluralLabel, cancellationToken);
}

internal static class ReferenceUsageAggregator
{
    public static async Task<IReadOnlyDictionary<Guid, ReferenceUsage>> ReadManyAsync(
        string listKey, IReadOnlyList<Guid> ids, IReadOnlyList<IReferenceUsageSource> sources,
        CancellationToken cancellationToken)
    {
        Dictionary<Guid, List<ReferenceCount>> counts = ids.Distinct().ToDictionary(id => id, _ => new List<ReferenceCount>());
        Guid[] distinctIds = counts.Keys.ToArray();
        foreach (IReferenceUsageSource source in sources)
        {
            if (distinctIds.Length == 0) continue;
            IReadOnlyDictionary<Guid, ReferenceCount> batch = await source.CountManyAsync(listKey, distinctIds, cancellationToken);
            if (batch.Count != counts.Count)
                throw new InvalidOperationException("Incomplete reference usage response.");
            foreach (KeyValuePair<Guid, List<ReferenceCount>> entry in counts)
            {
                if (!batch.TryGetValue(entry.Key, out ReferenceCount? count) || count is null || count.SourceKey != source.SourceKey)
                    throw new InvalidOperationException("Unexpected reference source key.");
                entry.Value.Add(count);
            }
        }
        return counts.ToDictionary(entry => entry.Key, entry => new ReferenceUsage(entry.Value));
    }
}
