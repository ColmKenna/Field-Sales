using System.Security.Claims;
using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

public sealed class UnassignedCoverageReader(DirectoryDbContext db)
{
    public Task<UnassignedCoveragePage> ReadAsync(ClaimsPrincipal actor, CancellationToken ct)
    {
        CoverageRules.RequireManagerOrHeadOffice(actor);
        return GeographyTransactions.RunAsync(db, async () =>
        {
            // One serializable SQL-filtered query for unassigned shops, customer names, and active-town status.
            // Unassigned rows need no staff-label lookup and cause no query per shop.
            var unassigned = await (
                from location in db.Locations.AsNoTracking()
                join customer in db.Customers on location.CustomerId equals customer.Id
                join town in db.Towns on location.TownId equals town.Id
                join county in db.Counties on town.CountyId equals county.Id
                join region in db.Regions on county.RegionId equals region.Id
                where !db.TerritoryAssignments.Any(assignment =>
                    assignment.LocationId == location.Id
                    || assignment.TownId == town.Id
                    || assignment.CountyId == county.Id
                    || assignment.RegionId == region.Id)
                select new UnassignedRow(
                    location.Id, location.Name,
                    customer.Id, customer.Name,
                    town.Id, town.Name,
                    county.Name, region.Name,
                    !town.IsArchived && !county.IsArchived && !region.IsArchived)).ToArrayAsync(ct);
            var towns = unassigned
                .GroupBy(row => row.TownId).Select(group =>
                {
                    var town = group.First();
                    int count = group.Count();
                    var locations = group.OrderBy(row => row.LocationName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(row => row.CustomerName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(row => row.LocationId).Select(row =>
                        {
                            var page = new LocationCoveragePage(row.LocationId, row.LocationName, row.TownId, row.TownName, null, count - 1);
                            return new UnassignedLocation(row.CustomerId, row.CustomerName,
                                new(page, null, 0, row.IsActiveTown, row.IsActiveTown, false));
                        }).ToArray();
                    return new UnassignedTown(town.TownId, town.TownName, town.CountyName, town.RegionName, locations);
                }).OrderBy(town => town.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(town => town.CountyName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(town => town.RegionName, StringComparer.OrdinalIgnoreCase).ThenBy(town => town.Id).ToArray();
            return new UnassignedCoveragePage(towns);
        }, ct);
    }

    private sealed record UnassignedRow(Guid LocationId, string LocationName, Guid CustomerId, string CustomerName,
        Guid TownId, string TownName, string CountyName, string RegionName, bool IsActiveTown);
}
