using System.Security.Claims;
using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

public sealed class RepTerritoryReader(DirectoryDbContext db, CoverageReadStore access,
    CoverageOwnershipReader ownership, CoverageStaffProvider staff)
{
    public async Task<RepTerritoryPage> ReadAsync(ClaimsPrincipal actor, string rep, CancellationToken ct)
    {
        rep = CoverageSubjects.Validate(rep, "RepSubject");
        // Identity requests cannot hold business SQL locks. Missing labels fail
        // closed; reporting authority is rechecked with the territory snapshot.
        var people = await staff.ListAsync(ct);
        StaffChoice Person(string subject)
        {
            var entry = CoverageStaffProvider.Find(people, subject);
            return new(entry.Subject, entry.DisplayName);
        }
        return await GeographyTransactions.RunAsync(db, async () =>
        {
            await access.RequireRepAccessAsync(actor, rep, ct);
            var manager = await db.RepReportingLines.AsNoTracking().Where(row => row.RepSubject == rep)
                .Select(row => row.ManagerSubject).SingleOrDefaultAsync(ct);
            var assignments = await db.TerritoryAssignments.AsNoTracking().ToArrayAsync(ct);
            var regions = (await db.Regions.AsNoTracking().ToArrayAsync(ct)).ToDictionary(row => row.Id);
            var counties = (await db.Counties.AsNoTracking().ToArrayAsync(ct)).ToDictionary(row => row.Id);
            var towns = (await db.Towns.AsNoTracking().ToArrayAsync(ct)).ToDictionary(row => row.Id);
            var paths = await ownership.Paths().ToArrayAsync(ct);
            return BuildTerritory(rep, manager, Person, assignments, paths, regions, counties, towns);
        }, ct);
    }

    private static RepTerritoryPage BuildTerritory(string rep, string? manager, Func<string, StaffChoice> person,
        TerritoryAssignment[] assignments, LocationOwnershipPath[] paths, IReadOnlyDictionary<Guid, Region> regions,
        IReadOnlyDictionary<Guid, County> counties, IReadOnlyDictionary<Guid, Town> towns)
    {
        var resolver = new EffectiveOwnerResolver(assignments);
        var owners = paths.ToDictionary(row => row.LocationId, resolver.Resolve);
        // Aggregate the existing resolver's answers, never copy its rule.
        TerritoryCarveOut[] CarveOuts(IEnumerable<LocationOwnershipPath> locations) => locations
            .Select(row => owners[row.LocationId]).Where(owner => owner is not null && owner.RepSubject != rep)
            .GroupBy(owner => owner!.RepSubject, StringComparer.Ordinal)
            .Select(group => new TerritoryCarveOut(person(group.Key), group.Count()))
            .OrderBy(row => row.Rep.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Rep.Subject, StringComparer.Ordinal).ToArray();
        var townAssignments = assignments.Where(row => row.TownId != null).ToDictionary(row => row.TownId!.Value);
        // Each unit's Locations, looked up once instead of scanning every path per assignment and per town.
        var byRegion = paths.ToLookup(path => path.RegionId);
        var byCounty = paths.ToLookup(path => path.CountyId);
        var byTown = paths.ToLookup(path => path.TownId);
        var byLocation = paths.ToLookup(path => path.LocationId);
        List<RepTerritoryAssignment> rows = [];
        foreach (var assignment in assignments.Where(row => row.RepSubject == rep))
        {
            var target = assignment.Target;
            var locations = (target.Level switch
            {
                TerritoryLevel.Region => byRegion[target.UnitId],
                TerritoryLevel.County => byCounty[target.UnitId],
                TerritoryLevel.Town => byTown[target.UnitId],
                _ => byLocation[target.UnitId]
            }).ToArray();
            var (name, context, archived) = Describe(target, locations);
            var children = target.Level == TerritoryLevel.County ? towns.Values.Where(town => town.CountyId == target.UnitId)
                .OrderBy(town => town.Name, StringComparer.OrdinalIgnoreCase).ThenBy(town => town.Id)
                .Select(town =>
                {
                    var townLocations = byTown[town.Id].ToArray();
                    var other = townAssignments.GetValueOrDefault(town.Id);
                    return new TerritoryTown(town.Id, town.Name, archived || town.IsArchived, townLocations.Length,
                        other is not null && other.RepSubject != rep ? person(other.RepSubject) : null, CarveOuts(townLocations));
                }).ToArray() : [];
            var details = new AssignedTerritoryDetails(new(assignment.Id, rep, target, Convert.ToBase64String(assignment.Version)), name);
            rows.Add(new(details, context, archived, locations.Length, CarveOuts(locations), children));
        }
        return new RepTerritoryPage(person(rep), manager is null ? null : person(manager),
            owners.Values.Count(owner => owner?.RepSubject == rep), rows.OrderBy(row => row.Assignment.Assignment.Target.Level)
                .ThenBy(row => row.Assignment.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Assignment.Assignment.Id).ToArray());

        (string Name, string Context, bool Archived) Describe(TerritoryTarget target, LocationOwnershipPath[] locations)
        {
            switch (target.Level)
            {
                case TerritoryLevel.Region:
                    var region = regions[target.UnitId];
                    return (region.Name, "", region.IsArchived);
                case TerritoryLevel.County:
                    var county = counties[target.UnitId];
                    var parent = regions[county.RegionId];
                    return (county.Name, parent.Name, county.IsArchived || parent.IsArchived);
                case TerritoryLevel.Town:
                    var town = towns[target.UnitId];
                    var townCounty = counties[town.CountyId];
                    var townRegion = regions[townCounty.RegionId];
                    return (town.Name, $"{townCounty.Name} · {townRegion.Name}",
                        town.IsArchived || townCounty.IsArchived || townRegion.IsArchived);
                default:
                    var path = locations.Single();
                    var locationTown = towns[path.TownId];
                    var locationCounty = counties[path.CountyId];
                    return (path.LocationName, $"{path.TownName} · {path.CountyName} · {path.RegionName}",
                        locationTown.IsArchived || locationCounty.IsArchived || regions[path.RegionId].IsArchived);
            }
        }
    }
}
