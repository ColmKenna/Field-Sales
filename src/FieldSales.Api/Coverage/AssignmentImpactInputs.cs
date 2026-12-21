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
    public static async Task<AssignmentImpactInputs> ReadAsync(DirectoryDbContext db, CoverageOwnershipReader ownership, CancellationToken ct)
    {
        // Conservative invalidation includes geography and reporting rows even when
        // an unrelated save changed them. A false refresh is safe; stale application isn't.
        var regions = await db.Regions.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new RegionRow(row.Id, row.Name, row.IsArchived, row.Version)).ToArrayAsync(ct);
        var counties = await db.Counties.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new CountyRow(row.Id, row.Name, row.RegionId, row.IsArchived, row.Version)).ToArrayAsync(ct);
        var towns = await db.Towns.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new TownRow(row.Id, row.Name, row.CountyId, row.IsArchived, row.Version)).ToArrayAsync(ct);
        var lines = await db.RepReportingLines.AsNoTracking().OrderBy(row => row.RepSubject)
            .Select(row => new ReportingLineRow(row.RepSubject, row.ManagerSubject, row.Version)).ToArrayAsync(ct);
        var paths = await ownership.Paths().ToArrayAsync(ct);
        return new(paths.OrderBy(row => row.LocationId).ToArray(),
            await db.TerritoryAssignments.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(ct),
            new(regions, counties, towns), lines);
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

    public string Fingerprint(IReadOnlyDictionary<string, StaffDirectoryEntry> staff, string actingRole) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Locations,
            Assignments = Assignments.Select(row => new { row.Id, row.RepSubject, row.Target, row.Version }),
            Geography, ReportingLines, actingRole,
            Staff = staff.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new
            { pair.Key, pair.Value.DisplayName, pair.Value.Available, Roles = pair.Value.Roles.Order(StringComparer.Ordinal).ToArray() })
        })));

    // The fingerprint serialises these rows, so their JSON names and order stay as they were.
    internal sealed record GeographyRows(
        [property: JsonPropertyName("regions")] RegionRow[] Regions,
        [property: JsonPropertyName("counties")] CountyRow[] Counties,
        [property: JsonPropertyName("towns")] TownRow[] Towns);
    internal sealed record RegionRow(Guid Id, string Name, bool IsArchived, byte[] Version);
    internal sealed record CountyRow(Guid Id, string Name, Guid RegionId, bool IsArchived, byte[] Version);
    internal sealed record TownRow(Guid Id, string Name, Guid CountyId, bool IsArchived, byte[] Version);
    internal sealed record ReportingLineRow(string RepSubject, string ManagerSubject, byte[] Version);
}
