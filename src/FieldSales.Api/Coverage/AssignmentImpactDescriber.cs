using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;

namespace FieldSales.Api.Coverage;

// Turns owner changes into the grouped sentences an impact preview shows, for adds, removals and transfers alike.
internal static class AssignmentImpactDescriber
{
    public static AssignmentImpactGroup[] Describe(IEnumerable<AssignmentOwnershipChange> changes,
        IReadOnlyDictionary<string, StaffDirectoryEntry> identities)
    {
        ImpactOwnerDetails? Owner(EffectiveOwner? owner) => owner is null ? null
            : new(new(owner.RepSubject, CoverageStaffProvider.Find(identities, owner.RepSubject).DisplayName),
                owner.Source.Target, owner.Source.Name);
        return changes.GroupBy(change => (Previous: change.Previous?.RepSubject, Next: change.Next?.RepSubject))
            .Select(group =>
            {
                var locations = group.Select(change => new ImpactLocationDetails(change.Location.LocationId,
                    change.Location.LocationName, Owner(change.Previous), Owner(change.Next))).ToArray();
                return new AssignmentImpactGroup(group.Key.Previous, group.Key.Next, Sentence(locations), locations);
            })
            .OrderByDescending(group => group.Locations.Count).ThenBy(group => group.Sentence, StringComparer.Ordinal).ToArray();
    }

    private static string Sentence(ImpactLocationDetails[] locations)
    {
        bool one = locations.Length == 1;
        string count = one ? "1 Location" : $"{locations.Length} Locations";
        string become = one ? "becomes" : "become";
        string move = one ? "moves" : "move";
        var first = locations[0];
        return first.NewOwner is null ? $"{count} {become} Unassigned"
            : first.PreviousOwner is null ? $"{count} {become} {first.NewOwner.Rep.Name}'s"
            : $"{count} {move} from {first.PreviousOwner.Rep.Name} to {first.NewOwner.Rep.Name}";
    }
}
