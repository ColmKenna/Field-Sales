using FieldSales.Api.Coverage;
using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.TabletSync;

/// <summary>Reads the directory locations and contacts assigned to a rep for a Morning Snapshot.</summary>
public interface IDirectorySnapshotReader
{
    Task<SnapshotLocation[]> ReadLocationsAsync(string repSubject, CancellationToken ct);
}

internal sealed class DirectorySnapshotReader(DirectoryDbContext directory, CoverageOwnershipReader ownership)
    : IDirectorySnapshotReader
{
    public Task<SnapshotLocation[]> ReadLocationsAsync(string repSubject, CancellationToken ct) =>
        GeographyTransactions.RunAsync(directory, async () =>
        {
            var paths = await ownership.PathsUnderRep(repSubject).ToArrayAsync(ct);
            if (paths.Length == 0) return Array.Empty<SnapshotLocation>();
            var resolver = new EffectiveOwnerResolver(await ownership.AssignmentsOn(paths).ToArrayAsync(ct));
            Guid[] assigned = paths.Where(path => resolver.Resolve(path)?.RepSubject == repSubject)
                .Select(path => path.LocationId).ToArray();
            var rows = await (from location in directory.Locations.AsNoTracking()
                              where assigned.Contains(location.Id)
                              join customer in directory.Customers on location.CustomerId equals customer.Id
                              join town in directory.Towns on location.TownId equals town.Id
                              join county in directory.Counties on town.CountyId equals county.Id
                              select new
                              {
                                  location.Id, location.Name, location.CustomerId, CustomerName = customer.Name,
                                  Town = new SnapshotTown(town.Id, town.Name, county.Name), location.Eircode,
                                  location.MainContactId, location.RetiredMainContactId
                              }).ToArrayAsync(ct);
            Guid[] mainIds = rows.Where(row => row.MainContactId != null).Select(row => row.MainContactId!.Value)
                .Distinct().ToArray();
            // Preserve the active-only MainContact field for older apps. The optional 1.2 field
            // carries the outgoing identity/status without presenting that person as an active Main.
            var contacts = await (from contact in directory.Contacts.AsNoTracking()
                                  where mainIds.Contains(contact.Id) && contact.Status == ContactStatus.Active
                                  join type in directory.ContactTypes on contact.ContactTypeId equals type.Id
                                  select new SnapshotContact(contact.Id, contact.Name, type.Name, contact.Phone, contact.Email))
                .ToDictionaryAsync(contact => contact.Id, ct);
            Guid[] retiredIds = rows.Where(row => row.RetiredMainContactId != null)
                .Select(row => row.RetiredMainContactId!.Value).Distinct().ToArray();
            var replacements = await directory.Contacts.AsNoTracking()
                .Where(contact => retiredIds.Contains(contact.Id))
                .Select(contact => new SnapshotMainContactReplacement(contact.Id, contact.Name, contact.Status == ContactStatus.Inactive))
                .ToDictionaryAsync(contact => contact.ContactId, ct);
            return rows.Select(row => new SnapshotLocation(row.Id, row.Name, row.CustomerId, row.CustomerName, row.Town,
                    row.Eircode, row.MainContactId is Guid main ? contacts.GetValueOrDefault(main) : null,
                    row.RetiredMainContactId is Guid retired ? replacements[retired] : null))
                .OrderBy(location => location.Name, StringComparer.OrdinalIgnoreCase).ThenBy(location => location.Id)
                .ToArray();
        }, ct);
}
