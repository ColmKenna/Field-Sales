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
            var repAssignments = await db.TerritoryAssignments.AsNoTracking()
                .Where(row => row.RepSubject == rep).ToArrayAsync(ct);
            if (repAssignments.Length == 0)
                return new RepTerritoryPage(Person(rep), manager is null ? null : Person(manager), 0, []);

            var paths = await ownership.PathsUnderRep(rep).ToArrayAsync(ct);
            var pathAssignments = paths.Length == 0 ? [] : await ownership.AssignmentsOn(paths).ToArrayAsync(ct);

            Guid[] assignedRegionIds = repAssignments.Where(row => row.RegionId != null).Select(row => row.RegionId!.Value).ToArray();
            Guid[] assignedCountyIds = repAssignments.Where(row => row.CountyId != null).Select(row => row.CountyId!.Value).ToArray();
            Guid[] assignedTownIds = repAssignments.Where(row => row.TownId != null).Select(row => row.TownId!.Value).ToArray();
            Guid[] assignedLocationIds = repAssignments.Where(row => row.LocationId != null).Select(row => row.LocationId!.Value).ToArray();
            Guid[] locationTownIds = assignedLocationIds.Length == 0 ? []
                : paths.Where(path => assignedLocationIds.Contains(path.LocationId)).Select(path => path.TownId).Distinct().ToArray();

            Guid[] neededTownIds = assignedTownIds.Concat(locationTownIds).Distinct().ToArray();
            var towns = (neededTownIds.Length == 0 && assignedCountyIds.Length == 0 ? []
                : await db.Towns.AsNoTracking()
                    .Where(town => neededTownIds.Contains(town.Id) || assignedCountyIds.Contains(town.CountyId))
                    .ToArrayAsync(ct)).ToDictionary(row => row.Id);

            Guid[] childTownIds = assignedCountyIds.Length == 0 ? []
                : towns.Values.Where(town => assignedCountyIds.Contains(town.CountyId)).Select(town => town.Id).ToArray();
            var childTownAssignments = childTownIds.Length == 0 ? []
                : await db.TerritoryAssignments.AsNoTracking()
                    .Where(row => row.TownId != null && childTownIds.Contains(row.TownId.Value))
                    .ToArrayAsync(ct);

            Guid[] neededCountyIds = assignedCountyIds.Concat(towns.Values.Select(town => town.CountyId)).Distinct().ToArray();
            var counties = (neededCountyIds.Length == 0 && assignedRegionIds.Length == 0 ? []
                : await db.Counties.AsNoTracking()
                    .Where(county => neededCountyIds.Contains(county.Id) || assignedRegionIds.Contains(county.RegionId))
                    .ToArrayAsync(ct)).ToDictionary(row => row.Id);

            Guid[] neededRegionIds = assignedRegionIds.Concat(counties.Values.Select(county => county.RegionId)).Distinct().ToArray();
            var regions = (neededRegionIds.Length == 0 ? []
                : await db.Regions.AsNoTracking()
                    .Where(region => neededRegionIds.Contains(region.Id))
                    .ToArrayAsync(ct)).ToDictionary(row => row.Id);

            var assignments = repAssignments.Concat(pathAssignments).Concat(childTownAssignments)
                .DistinctBy(row => row.Id).ToArray();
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
            string[]? regionCounties = target.Level == TerritoryLevel.Region
                ? counties.Values.Where(county => county.RegionId == target.UnitId)
                    .OrderBy(county => county.Name, StringComparer.OrdinalIgnoreCase).ThenBy(county => county.Id)
                    .Select(county => county.Name).ToArray()
                : null;
            var details = new AssignedTerritoryDetails(new(assignment.Id, rep, target, Convert.ToBase64String(assignment.Version)), name);
            rows.Add(new(details, context, archived, locations.Length, CarveOuts(locations), children, regionCounties));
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
