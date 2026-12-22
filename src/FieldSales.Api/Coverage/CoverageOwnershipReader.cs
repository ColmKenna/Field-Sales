using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

public sealed record OwnershipSnapshot(IReadOnlyList<LocationOwnershipPath> Locations,
    IReadOnlyDictionary<Guid, EffectiveOwner?> Owners);

// Uses the caller's context/transaction; never starts a nested transaction.
public sealed class CoverageOwnershipReader(DirectoryDbContext db)
{
    public IQueryable<LocationOwnershipPath> Paths(Guid? id = null, Guid? townId = null) => Query(id: id, townId: townId);

    /// <summary>The Locations at or under the target.</summary>
    public IQueryable<LocationOwnershipPath> PathsWithin(TerritoryTarget target) => target.Level switch
    {
        TerritoryLevel.Region => Query(regionId: target.UnitId),
        TerritoryLevel.County => Query(countyId: target.UnitId),
        TerritoryLevel.Town => Query(townId: target.UnitId),
        TerritoryLevel.Location => Query(id: target.UnitId),
        _ => throw new CoverageValidationException("Target.Level", "Choose a territory level.")
    };

    /// <summary>The Locations in towns that can take new coverage (town, county and region all unarchived).</summary>
    public IQueryable<LocationOwnershipPath> ActivePaths() => Query(activeOnly: true);

    /// <summary>The Locations under at least one of the rep's assignments: the only ones the rep can own.</summary>
    public IQueryable<LocationOwnershipPath> PathsUnderRep(string repSubject) => Query(underRep: repSubject);

    // Null filters drop out of the SQL: EF Core compiles one shape per combination of null parameters.
    private IQueryable<LocationOwnershipPath> Query(Guid? id = null, Guid? townId = null, Guid? countyId = null,
        Guid? regionId = null, bool activeOnly = false, string? underRep = null) =>
        from location in db.Locations.AsNoTracking()
        where (id == null || location.Id == id) && (townId == null || location.TownId == townId)
        join town in db.Towns on location.TownId equals town.Id
        join county in db.Counties on town.CountyId equals county.Id
        join region in db.Regions on county.RegionId equals region.Id
        where (countyId == null || county.Id == countyId) && (regionId == null || region.Id == regionId)
            && (!activeOnly || !town.IsArchived && !county.IsArchived && !region.IsArchived)
            && (underRep == null || db.TerritoryAssignments.Any(assignment => assignment.RepSubject == underRep
                && (assignment.LocationId == location.Id || assignment.TownId == town.Id
                    || assignment.CountyId == county.Id || assignment.RegionId == region.Id)))
        select new LocationOwnershipPath(location.Id, location.Name, town.Id, town.Name,
            county.Id, county.Name, region.Id, region.Name);

    /// <summary>Every assignment on the units these Locations sit in, at any level.</summary>
    public IQueryable<TerritoryAssignment> AssignmentsOn(IReadOnlyCollection<LocationOwnershipPath> paths)
    {
        Guid[] regions = paths.Select(path => path.RegionId).Distinct().ToArray();
        Guid[] counties = paths.Select(path => path.CountyId).Distinct().ToArray();
        Guid[] towns = paths.Select(path => path.TownId).Distinct().ToArray();
        Guid[] locations = paths.Select(path => path.LocationId).ToArray();
        return db.TerritoryAssignments.AsNoTracking().Where(row =>
            row.RegionId != null && regions.Contains(row.RegionId.Value)
            || row.CountyId != null && counties.Contains(row.CountyId.Value)
            || row.TownId != null && towns.Contains(row.TownId.Value)
            || row.LocationId != null && locations.Contains(row.LocationId.Value));
    }

    /// <summary>Every assignment on the specified unit IDs, seeking each level's filtered unique index separately.</summary>
    public async Task<TerritoryAssignment[]> ReadAssignmentsOnAsync(
        IReadOnlyCollection<Guid> regionIds,
        IReadOnlyCollection<Guid> countyIds,
        IReadOnlyCollection<Guid> townIds,
        IReadOnlyCollection<Guid> locationIds,
        CancellationToken ct)
    {
        List<TerritoryAssignment> results = [];

        if (regionIds.Count == 1)
        {
            Guid regionId = regionIds.First();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.RegionId != null && row.RegionId == regionId).ToArrayAsync(ct));
        }
        else if (regionIds.Count > 1)
        {
            Guid[] ids = regionIds as Guid[] ?? regionIds.ToArray();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.RegionId != null && ids.Contains(row.RegionId.Value)).ToArrayAsync(ct));
        }

        if (countyIds.Count == 1)
        {
            Guid countyId = countyIds.First();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.CountyId != null && row.CountyId == countyId).ToArrayAsync(ct));
        }
        else if (countyIds.Count > 1)
        {
            Guid[] ids = countyIds as Guid[] ?? countyIds.ToArray();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.CountyId != null && ids.Contains(row.CountyId.Value)).ToArrayAsync(ct));
        }

        if (townIds.Count == 1)
        {
            Guid townId = townIds.First();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.TownId != null && row.TownId == townId).ToArrayAsync(ct));
        }
        else if (townIds.Count > 1)
        {
            Guid[] ids = townIds as Guid[] ?? townIds.ToArray();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.TownId != null && ids.Contains(row.TownId.Value)).ToArrayAsync(ct));
        }

        if (locationIds.Count == 1)
        {
            Guid locationId = locationIds.First();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.LocationId != null && row.LocationId == locationId).ToArrayAsync(ct));
        }
        else if (locationIds.Count > 1)
        {
            Guid[] ids = locationIds as Guid[] ?? locationIds.ToArray();
            results.AddRange(await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.LocationId != null && ids.Contains(row.LocationId.Value)).ToArrayAsync(ct));
        }

        return results.DistinctBy(row => row.Id).OrderBy(row => row.Id).ToArray();
    }

    public async Task<OwnershipSnapshot> ReadAllAsync(CancellationToken ct)
    {
        var paths = await Paths().ToArrayAsync(ct);
        var resolver = new EffectiveOwnerResolver(await db.TerritoryAssignments.AsNoTracking().ToArrayAsync(ct));
        return new(paths, paths.ToDictionary(path => path.LocationId, resolver.Resolve));
    }

    public async Task<EffectiveOwner?> ResolveAsync(Location location, CancellationToken ct, string townField = "TownId")
    {
        // Preflight runs before the write transaction; retirement may win after
        // the form's Town validation. Preserve the existing validation response.
        var path = await (from town in db.Towns.AsNoTracking()
            where town.Id == location.TownId
            join county in db.Counties on town.CountyId equals county.Id
            join region in db.Regions on county.RegionId equals region.Id
            select new LocationOwnershipPath(location.Id, location.Name, town.Id, town.Name,
                county.Id, county.Name, region.Id, region.Name)).SingleOrDefaultAsync(ct)
            ?? throw new CustomerDirectoryValidationException(townField, "Choose a town");
        var assignments = await db.TerritoryAssignments.AsNoTracking().Where(assignment =>
            assignment.LocationId == path.LocationId || assignment.TownId == path.TownId
            || assignment.CountyId == path.CountyId || assignment.RegionId == path.RegionId).ToArrayAsync(ct);
        return new EffectiveOwnerResolver(assignments).Resolve(path);
    }
}
