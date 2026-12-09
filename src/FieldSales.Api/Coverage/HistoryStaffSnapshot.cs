using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;

namespace FieldSales.Api.Coverage;

// Trusted staff labels captured for a history record: the actor must be an available Head Office User or Sales Manager.
public sealed class HistoryStaffSnapshot
{
    private readonly IReadOnlyDictionary<string, StaffDirectoryEntry> entries;
    public StaffDirectoryEntry Actor { get; }
    public HistoryStaffSnapshot(string actorSubject, IEnumerable<StaffDirectoryEntry> staff)
    {
        entries = StaffDirectoryContract.Validate(staff);
        Actor = Find(actorSubject);
        if (!Actor.Available || !Actor.Roles.Any(role => role is BusinessRoles.HeadOfficeUser or BusinessRoles.SalesManager))
            throw new CoverageIdentityUnavailableException();
    }
    public StaffDirectoryEntry Find(string subject) => entries.TryGetValue(subject, out var entry)
        ? entry : throw new CoverageIdentityUnavailableException();
}
