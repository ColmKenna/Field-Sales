using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

/// <summary>Everything an assignment preview or save depends on, read in the caller's serializable transaction.</summary>
internal sealed record AssignmentImpactInputs(LocationOwnershipPath[] Locations, TerritoryAssignment[] Assignments,
    AssignmentImpactInputs.GeographyRows Geography, AssignmentImpactInputs.ReportingLineRow[] ReportingLines)
{
    public static Task<AssignmentImpactInputs> ReadForTargetAsync(
        DirectoryDbContext db,
        CoverageOwnershipReader ownership,
        TerritoryTarget target,
        string repSubject,
        CancellationToken ct) =>
        ReadForSubtreesAsync(db, ownership, [target], [], [repSubject], ct);

    public static Task<AssignmentImpactInputs> ReadForTargetsAsync(
        DirectoryDbContext db,
        CoverageOwnershipReader ownership,
        IReadOnlyCollection<TerritoryAssignment> seedAssignments,
        string sourceRepSubject,
        IEnumerable<string> additionalRepSubjects,
        CancellationToken ct)
    {
        var targets = seedAssignments
            .Where(row => string.Equals(row.RepSubject, sourceRepSubject, StringComparison.Ordinal))
            .Select(row => row.Target)
            .Distinct()
            .ToArray();
        return ReadForSubtreesAsync(db, ownership, targets, seedAssignments, additionalRepSubjects, ct);
    }

    public static async Task<TransferReviewInputs> ReadTransferReviewAsync(
        DirectoryDbContext db,
        CoverageOwnershipReader ownership,
        string sourceRepSubject,
        IReadOnlyCollection<string> eligibleRecipientSubjects,
        string? managerSubject,
        CancellationToken ct)
    {
        var sourceAssignments = await db.TerritoryAssignments.AsNoTracking()
            .Where(row => row.RepSubject == sourceRepSubject)
            .OrderBy(row => row.Id)
            .ToArrayAsync(ct);

        var reportingLines = managerSubject is not null
            ? await db.RepReportingLines.AsNoTracking()
                .Where(row => row.ManagerSubject == managerSubject)
                .OrderBy(row => row.RepSubject)
                .Select(row => new ReportingLineRow(row.RepSubject, row.ManagerSubject, row.Version))
                .ToArrayAsync(ct)
            : await ReadReportingLinesAsync(db, eligibleRecipientSubjects, ct);

        if (sourceAssignments.Length == 0)
            return new([], [], [], [], reportingLines);

        Guid[] rootRegionIds = sourceAssignments.Where(row => row.RegionId is not null).Select(row => row.RegionId!.Value).Distinct().ToArray();
        Guid[] rootCountyIds = sourceAssignments.Where(row => row.CountyId is not null).Select(row => row.CountyId!.Value).Distinct().ToArray();
        Guid[] rootTownIds = sourceAssignments.Where(row => row.TownId is not null).Select(row => row.TownId!.Value).Distinct().ToArray();
        Guid[] rootLocationIds = sourceAssignments.Where(row => row.LocationId is not null).Select(row => row.LocationId!.Value).Distinct().ToArray();

        var childCounties = await ReadCountiesByRegionsAsync(db, rootRegionIds, ct);
        var childTowns = await ReadTownsByCountiesAsync(db, rootCountyIds, ct);
        var directLocations = await ReadLocationsByIdsAsync(db, rootLocationIds, ct);

        var townsById = childTowns.ToDictionary(row => row.Id);
        Guid[] missingTownIds = rootTownIds.Concat(directLocations.Select(row => row.TownId))
            .Distinct().Where(id => !townsById.ContainsKey(id)).ToArray();
        foreach (var town in await ReadTownsByIdsAsync(db, missingTownIds, ct))
            townsById[town.Id] = town;

        var countiesById = childCounties.ToDictionary(row => row.Id);
        Guid[] missingCountyIds = rootCountyIds.Concat(townsById.Values.Select(row => row.CountyId))
            .Distinct().Where(id => !countiesById.ContainsKey(id)).ToArray();
        foreach (var county in await ReadCountiesByIdsAsync(db, missingCountyIds, ct))
            countiesById[county.Id] = county;

        Guid[] allRegionIds = rootRegionIds.Concat(countiesById.Values.Select(row => row.RegionId)).Distinct().ToArray();
        var regionsById = (await ReadRegionsByIdsAsync(db, allRegionIds, ct)).ToDictionary(row => row.Id);

        Guid[] childCountyIds = childCounties.Select(row => row.Id).ToArray();
        Guid[] childTownIds = childTowns.Select(row => row.Id).ToArray();
        var childAssignments = await ownership.ReadAssignmentsOnAsync([], childCountyIds, childTownIds, [], ct);
        var assignments = sourceAssignments.Concat(childAssignments).DistinctBy(row => row.Id).OrderBy(row => row.Id).ToArray();

        Dictionary<TerritoryTarget, int> counts = [];
        foreach (var location in directLocations)
            counts[new(TerritoryLevel.Location, location.Id)] = 1;

        Guid[] townIdsToCount = rootTownIds.Concat(childTownIds).Distinct().ToArray();
        if (townIdsToCount.Length > 0)
        {
            var townCounts = townIdsToCount.Length == 1
                ? await db.Locations.AsNoTracking()
                    .Where(row => row.TownId == townIdsToCount[0])
                    .GroupBy(row => row.TownId)
                    .Select(group => new { TownId = group.Key, Count = group.Count() })
                    .ToArrayAsync(ct)
                : await db.Locations.AsNoTracking()
                    .Where(row => townIdsToCount.Contains(row.TownId))
                    .GroupBy(row => row.TownId)
                    .Select(group => new { TownId = group.Key, Count = group.Count() })
                    .ToArrayAsync(ct);
            foreach (var item in townCounts)
                counts[new(TerritoryLevel.Town, item.TownId)] = item.Count;
            foreach (var countyId in rootCountyIds)
                counts[new(TerritoryLevel.County, countyId)] = childTowns
                    .Where(row => row.CountyId == countyId)
                    .Sum(row => counts.GetValueOrDefault(new(TerritoryLevel.Town, row.Id)));
        }

        Guid[] regionChildCountyIdsToCount = childCountyIds.Except(rootCountyIds).ToArray();
        if (regionChildCountyIdsToCount.Length > 0)
        {
            var countyCounts = regionChildCountyIdsToCount.Length == 1
                ? await (from town in db.Towns.AsNoTracking()
                    where town.CountyId == regionChildCountyIdsToCount[0]
                    join location in db.Locations.AsNoTracking() on town.Id equals location.TownId
                    group location by town.CountyId into grouped
                    select new { CountyId = grouped.Key, Count = grouped.Count() }).ToArrayAsync(ct)
                : await (from town in db.Towns.AsNoTracking()
                    where regionChildCountyIdsToCount.Contains(town.CountyId)
                    join location in db.Locations.AsNoTracking() on town.Id equals location.TownId
                    group location by town.CountyId into grouped
                    select new { CountyId = grouped.Key, Count = grouped.Count() }).ToArrayAsync(ct);
            foreach (var item in countyCounts)
                counts[new(TerritoryLevel.County, item.CountyId)] = item.Count;
        }

        foreach (var regionId in rootRegionIds)
            counts[new(TerritoryLevel.Region, regionId)] = childCounties
                .Where(row => row.RegionId == regionId)
                .Sum(row => counts.GetValueOrDefault(new(TerritoryLevel.County, row.Id)));

        var regionArchived = regionsById.ToDictionary(pair => pair.Key, pair => pair.Value.IsArchived);
        var countyArchived = countiesById.ToDictionary(pair => pair.Key, pair => pair.Value.IsArchived || regionArchived[pair.Value.RegionId]);
        var townArchived = townsById.ToDictionary(pair => pair.Key, pair => pair.Value.IsArchived || countyArchived[pair.Value.CountyId]);

        var units = regionsById.Values.OrderBy(row => row.Id)
            .Select(row => new TransferUnit(new(TerritoryLevel.Region, row.Id), null, row.Name, row.IsArchived))
            .Concat(countiesById.Values.OrderBy(row => row.Id).Select(row => new TransferUnit(new(TerritoryLevel.County, row.Id),
                new(TerritoryLevel.Region, row.RegionId), row.Name, countyArchived[row.Id])))
            .Concat(townsById.Values.OrderBy(row => row.Id).Select(row => new TransferUnit(new(TerritoryLevel.Town, row.Id),
                new(TerritoryLevel.County, row.CountyId), row.Name, townArchived[row.Id])))
            .Concat(directLocations.OrderBy(row => row.Id).Select(row => new TransferUnit(new(TerritoryLevel.Location, row.Id),
                new(TerritoryLevel.Town, row.TownId), row.Name, townArchived[row.TownId])))
            .ToArray();

        return new(sourceAssignments, assignments, units, counts, reportingLines);
    }

    private static async Task<AssignmentImpactInputs> ReadForSubtreesAsync(
        DirectoryDbContext db,
        CoverageOwnershipReader ownership,
        IReadOnlyCollection<TerritoryTarget> targets,
        IReadOnlyCollection<TerritoryAssignment> seedAssignments,
        IEnumerable<string> extraRepSubjects,
        CancellationToken ct)
    {
        Guid[] targetRegionIds = targets.Where(row => row.Level == TerritoryLevel.Region).Select(row => row.UnitId).Distinct().ToArray();
        Guid[] targetCountyIds = targets.Where(row => row.Level == TerritoryLevel.County).Select(row => row.UnitId).Distinct().ToArray();
        Guid[] targetTownIds = targets.Where(row => row.Level == TerritoryLevel.Town).Select(row => row.UnitId).Distinct().ToArray();
        Guid[] targetLocationIds = targets.Where(row => row.Level == TerritoryLevel.Location).Select(row => row.UnitId).Distinct().ToArray();

        // Downward expansion: load all descendants (including empty and archived units).
        var countiesById = (await ReadCountiesByRegionsAsync(db, targetRegionIds, ct)).ToDictionary(row => row.Id);
        Guid[] countiesForTownExpansion = targetCountyIds.Concat(countiesById.Keys).Distinct().ToArray();
        var townsById = (await ReadTownsByCountiesAsync(db, countiesForTownExpansion, ct)).ToDictionary(row => row.Id);

        Guid[] townsForLocationExpansion = targetTownIds.Concat(townsById.Keys).Distinct().ToArray();
        var locationsById = (await ReadLocationsByTownsAsync(db, townsForLocationExpansion, ct)).ToDictionary(row => row.Id);
        Guid[] missingLocationIds = targetLocationIds.Where(id => !locationsById.ContainsKey(id)).ToArray();
        foreach (var location in await ReadLocationsByIdsAsync(db, missingLocationIds, ct))
            locationsById[location.Id] = location;

        // Upward expansion: load ancestor chains so removal fallbacks, parent rename invalidation,
        // and cascaded archive status match full-directory reads.
        Guid[] missingTownIds = targetTownIds.Concat(locationsById.Values.Select(row => row.TownId))
            .Distinct().Where(id => !townsById.ContainsKey(id)).ToArray();
        foreach (var town in await ReadTownsByIdsAsync(db, missingTownIds, ct))
            townsById[town.Id] = town;

        Guid[] missingCountyIds = targetCountyIds.Concat(townsById.Values.Select(row => row.CountyId))
            .Distinct().Where(id => !countiesById.ContainsKey(id)).ToArray();
        foreach (var county in await ReadCountiesByIdsAsync(db, missingCountyIds, ct))
            countiesById[county.Id] = county;

        Guid[] allRegionIds = targetRegionIds.Concat(countiesById.Values.Select(row => row.RegionId)).Distinct().ToArray();
        var regionsById = (await ReadRegionsByIdsAsync(db, allRegionIds, ct)).ToDictionary(row => row.Id);

        var paths = locationsById.Values
            .OrderBy(row => row.Id)
            .Select(location =>
            {
                var town = townsById[location.TownId];
                var county = countiesById[town.CountyId];
                var region = regionsById[county.RegionId];
                return new LocationOwnershipPath(location.Id, location.Name, town.Id, town.Name,
                    county.Id, county.Name, region.Id, region.Name);
            })
            .ToArray();

        var scopedAssignments = await ownership.ReadAssignmentsOnAsync(
            regionsById.Keys, countiesById.Keys, townsById.Keys, locationsById.Keys, ct);
        var assignments = seedAssignments.Count == 0
            ? scopedAssignments
            : scopedAssignments.Concat(seedAssignments).DistinctBy(row => row.Id).OrderBy(row => row.Id).ToArray();

        var repSubjects = assignments.Select(row => row.RepSubject)
            .Concat(extraRepSubjects)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var lines = await ReadReportingLinesAsync(db, repSubjects, ct);

        return new(
            paths,
            assignments,
            new(
                regionsById.Values.OrderBy(row => row.Id).ToArray(),
                countiesById.Values.OrderBy(row => row.Id).ToArray(),
                townsById.Values.OrderBy(row => row.Id).ToArray()),
            lines);
    }

    private static Task<RegionRow[]> ReadRegionsByIdsAsync(DirectoryDbContext db, Guid[] ids, CancellationToken ct) =>
        ids.Length switch
        {
            0 => Task.FromResult(Array.Empty<RegionRow>()),
            1 => db.Regions.AsNoTracking().Where(row => row.Id == ids[0])
                .Select(row => new RegionRow(row.Id, row.Name, row.IsArchived, row.Version)).ToArrayAsync(ct),
            _ => db.Regions.AsNoTracking().Where(row => ids.Contains(row.Id))
                .Select(row => new RegionRow(row.Id, row.Name, row.IsArchived, row.Version)).ToArrayAsync(ct)
        };

    private static Task<CountyRow[]> ReadCountiesByIdsAsync(DirectoryDbContext db, Guid[] ids, CancellationToken ct) =>
        ids.Length switch
        {
            0 => Task.FromResult(Array.Empty<CountyRow>()),
            1 => db.Counties.AsNoTracking().Where(row => row.Id == ids[0])
                .Select(row => new CountyRow(row.Id, row.Name, row.RegionId, row.IsArchived, row.Version)).ToArrayAsync(ct),
            _ => db.Counties.AsNoTracking().Where(row => ids.Contains(row.Id))
                .Select(row => new CountyRow(row.Id, row.Name, row.RegionId, row.IsArchived, row.Version)).ToArrayAsync(ct)
        };

    private static Task<CountyRow[]> ReadCountiesByRegionsAsync(DirectoryDbContext db, Guid[] regionIds, CancellationToken ct) =>
        regionIds.Length switch
        {
            0 => Task.FromResult(Array.Empty<CountyRow>()),
            1 => db.Counties.AsNoTracking().Where(row => row.RegionId == regionIds[0])
                .Select(row => new CountyRow(row.Id, row.Name, row.RegionId, row.IsArchived, row.Version)).ToArrayAsync(ct),
            _ => db.Counties.AsNoTracking().Where(row => regionIds.Contains(row.RegionId))
                .Select(row => new CountyRow(row.Id, row.Name, row.RegionId, row.IsArchived, row.Version)).ToArrayAsync(ct)
        };

    private static Task<TownRow[]> ReadTownsByIdsAsync(DirectoryDbContext db, Guid[] ids, CancellationToken ct) =>
        ids.Length switch
        {
            0 => Task.FromResult(Array.Empty<TownRow>()),
            1 => db.Towns.AsNoTracking().Where(row => row.Id == ids[0])
                .Select(row => new TownRow(row.Id, row.Name, row.CountyId, row.IsArchived, row.Version)).ToArrayAsync(ct),
            _ => db.Towns.AsNoTracking().Where(row => ids.Contains(row.Id))
                .Select(row => new TownRow(row.Id, row.Name, row.CountyId, row.IsArchived, row.Version)).ToArrayAsync(ct)
        };

    private static Task<TownRow[]> ReadTownsByCountiesAsync(DirectoryDbContext db, Guid[] countyIds, CancellationToken ct) =>
        countyIds.Length switch
        {
            0 => Task.FromResult(Array.Empty<TownRow>()),
            1 => db.Towns.AsNoTracking().Where(row => row.CountyId == countyIds[0])
                .Select(row => new TownRow(row.Id, row.Name, row.CountyId, row.IsArchived, row.Version)).ToArrayAsync(ct),
            _ => db.Towns.AsNoTracking().Where(row => countyIds.Contains(row.CountyId))
                .Select(row => new TownRow(row.Id, row.Name, row.CountyId, row.IsArchived, row.Version)).ToArrayAsync(ct)
        };

    private static Task<LocationRow[]> ReadLocationsByIdsAsync(DirectoryDbContext db, Guid[] ids, CancellationToken ct) =>
        ids.Length switch
        {
            0 => Task.FromResult(Array.Empty<LocationRow>()),
            1 => db.Locations.AsNoTracking().Where(row => row.Id == ids[0])
                .Select(row => new LocationRow(row.Id, row.Name, row.TownId)).ToArrayAsync(ct),
            _ => db.Locations.AsNoTracking().Where(row => ids.Contains(row.Id))
                .Select(row => new LocationRow(row.Id, row.Name, row.TownId)).ToArrayAsync(ct)
        };

    private static Task<LocationRow[]> ReadLocationsByTownsAsync(DirectoryDbContext db, Guid[] townIds, CancellationToken ct) =>
        townIds.Length switch
        {
            0 => Task.FromResult(Array.Empty<LocationRow>()),
            1 => db.Locations.AsNoTracking().Where(row => row.TownId == townIds[0])
                .Select(row => new LocationRow(row.Id, row.Name, row.TownId)).ToArrayAsync(ct),
            _ => db.Locations.AsNoTracking().Where(row => townIds.Contains(row.TownId))
                .Select(row => new LocationRow(row.Id, row.Name, row.TownId)).ToArrayAsync(ct)
        };

    private static async Task<ReportingLineRow[]> ReadReportingLinesAsync(DirectoryDbContext db, IReadOnlyCollection<string> repSubjects, CancellationToken ct)
    {
        if (repSubjects.Count == 0)
            return [];
        string[] subjects = repSubjects as string[] ?? repSubjects.ToArray();
        if (subjects.Length <= 3)
        {
            List<ReportingLineRow> rows = new(subjects.Length);
            foreach (string subject in subjects.OrderBy(item => item, StringComparer.Ordinal))
            {
                var row = await db.RepReportingLines.AsNoTracking()
                    .Where(item => item.RepSubject == subject)
                    .Select(item => new ReportingLineRow(item.RepSubject, item.ManagerSubject, item.Version))
                    .SingleOrDefaultAsync(ct);
                if (row is not null) rows.Add(row);
            }
            return rows.ToArray();
        }
        return await db.RepReportingLines.AsNoTracking()
            .Where(row => subjects.Contains(row.RepSubject))
            .OrderBy(row => row.RepSubject)
            .Select(row => new ReportingLineRow(row.RepSubject, row.ManagerSubject, row.Version))
            .ToArrayAsync(ct);
    }

    public OwnershipSnapshot Owners(IEnumerable<TerritoryAssignment>? assignments = null)
    {
        var resolver = new EffectiveOwnerResolver(assignments ?? Assignments);
        return new(Locations, Locations.ToDictionary(path => path.LocationId, resolver.Resolve));
    }

    /// <summary>Every unit, including empty and archived ones. Archiving rolls down: a unit is archived
    /// when it or any unit above it is, and a Location is archived when its Town is.</summary>
    public TransferUnit[] Units()
    {
        var regionArchived = Geography.Regions.ToDictionary(row => row.Id, row => row.IsArchived);
        var countyArchived = Geography.Counties.ToDictionary(row => row.Id, row => row.IsArchived || regionArchived[row.RegionId]);
        var townArchived = Geography.Towns.ToDictionary(row => row.Id, row => row.IsArchived || countyArchived[row.CountyId]);
        return Geography.Regions.Select(row => new TransferUnit(new(TerritoryLevel.Region, row.Id), null, row.Name, row.IsArchived))
            .Concat(Geography.Counties.Select(row => new TransferUnit(new(TerritoryLevel.County, row.Id),
                new(TerritoryLevel.Region, row.RegionId), row.Name, countyArchived[row.Id])))
            .Concat(Geography.Towns.Select(row => new TransferUnit(new(TerritoryLevel.Town, row.Id),
                new(TerritoryLevel.County, row.CountyId), row.Name, townArchived[row.Id])))
            .Concat(Locations.Select(row => new TransferUnit(new(TerritoryLevel.Location, row.LocationId),
                new(TerritoryLevel.Town, row.TownId), row.LocationName, townArchived[row.TownId]))).ToArray();
    }

    internal byte[] SerializeFingerprint(IReadOnlyDictionary<string, StaffDirectoryEntry> staff, string actingRole) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            Locations,
            Assignments = Assignments.Select(row => new { row.Id, row.RepSubject, row.Target, row.Version }),
            Geography, ReportingLines, actingRole,
            Staff = staff.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new
            { pair.Key, pair.Value.DisplayName, pair.Value.Available, Roles = pair.Value.Roles.Order(StringComparer.Ordinal).ToArray() })
        });

    public string Fingerprint(IReadOnlyDictionary<string, StaffDirectoryEntry> staff, string actingRole) =>
        Convert.ToHexString(SHA256.HashData(SerializeFingerprint(staff, actingRole)));

    // The fingerprint serialises these rows, so their JSON names and order stay as they were.
    internal sealed record GeographyRows(
        [property: JsonPropertyName("regions")] RegionRow[] Regions,
        [property: JsonPropertyName("counties")] CountyRow[] Counties,
        [property: JsonPropertyName("towns")] TownRow[] Towns);
    internal sealed record RegionRow(Guid Id, string Name, bool IsArchived, byte[] Version);
    internal sealed record CountyRow(Guid Id, string Name, Guid RegionId, bool IsArchived, byte[] Version);
    internal sealed record TownRow(Guid Id, string Name, Guid CountyId, bool IsArchived, byte[] Version);
    internal sealed record ReportingLineRow(string RepSubject, string ManagerSubject, byte[] Version);
    internal sealed record TransferReviewInputs(
        TerritoryAssignment[] SourceAssignments,
        TerritoryAssignment[] Assignments,
        TransferUnit[] Units,
        Dictionary<TerritoryTarget, int> LocationCounts,
        ReportingLineRow[] ReportingLines);
    private sealed record LocationRow(Guid Id, string Name, Guid TownId);
}
