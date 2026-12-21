using FieldSales.Api.Catalogue;
using FieldSales.ReferenceData;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Directory;

public static class GeographyLists
{
    public static ReferenceListDefinition Definition(string level) => level switch
    {
        "regions" => new(level, "Region", "Regions", ["counties", "territory-assignments"]),
        "counties" => new(level, "County", "Counties", ["towns", "territory-assignments"]),
        "towns" => new(level, "Town", "Towns", ["locations", "territory-assignments"]),
        _ => throw new GeographyValidationException("Choose a geography level.")
    };
}

/// <summary>Directory sources use the request's DirectoryDbContext and retirement transaction.</summary>
public sealed class GeographyUsageReader([FromKeyedServices("directory")] IEnumerable<IReferenceUsageSource> sources) : IReferenceUsageReader
{
    public async Task<ReferenceUsage> ReadAsync(ReferenceItemKey item, CancellationToken ct) =>
        (await ReadManyAsync(item.ListKey, [item.ItemId], ct))[item.ItemId];

    public async Task<IReadOnlyDictionary<Guid, ReferenceUsage>> ReadManyAsync(string level,
        IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        try
        {
            var required = GeographyLists.Definition(level).RequiredUsageSources;
            var applicable = sources.Where(source => source.Supports(level)).ToArray();
            if (applicable.Select(source => source.SourceKey).Distinct().Count() != applicable.Length
                || required.Any(key => !applicable.Any(source => source.SourceKey == key)))
                throw new InvalidOperationException("Required geography usage sources are missing or duplicated.");
            var usages = await ReferenceUsageAggregator.ReadManyAsync(level, ids, applicable, ct);
            // Keep existing public usage rows unchanged when no assignment exists.
            // The additional source is still required and fully validated above.
            return usages.ToDictionary(pair => pair.Key, pair => new ReferenceUsage(pair.Value.Counts
                .Where(count => count.SourceKey != TerritoryGeographyUsageSource.Key || count.Count != 0).ToArray()));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { throw new ReferenceUsageUnavailableException("Geography usage could not be checked.", exception); }
    }
}

public sealed class TerritoryGeographyUsageSource(DirectoryDbContext db) : IReferenceUsageSource
{
    public const string Key = "territory-assignments";
    public string SourceKey => Key;
    public bool Supports(string listKey) => listKey is "regions" or "counties" or "towns";
    public async Task<ReferenceCount> CountAsync(ReferenceItemKey item, CancellationToken ct) =>
        (await CountManyAsync(item.ListKey, [item.ItemId], ct))[item.ItemId];
    public Task<IReadOnlyDictionary<Guid, ReferenceCount>> CountManyAsync(string listKey, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var query = listKey switch
        {
            "regions" => db.TerritoryAssignments.Where(row => row.RegionId != null).Select(row => row.RegionId!.Value),
            "counties" => db.TerritoryAssignments.Where(row => row.CountyId != null).Select(row => row.CountyId!.Value),
            "towns" => db.TerritoryAssignments.Where(row => row.TownId != null).Select(row => row.TownId!.Value),
            _ => throw new InvalidOperationException("Choose a geography level.")
        };
        return query.Where(id => ids.Contains(id))
            .CountByIdAsync(ids, SourceKey, "territory assignment", "territory assignments", ct);
    }
}
