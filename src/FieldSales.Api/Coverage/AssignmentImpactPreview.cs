namespace FieldSales.Api.Coverage;

public sealed record AssignmentOwnershipChange(LocationOwnershipPath Location, EffectiveOwner? Previous, EffectiveOwner? Next);

// A dry run of the same resolver used for reads and writes, with no I/O or mutation.
public static class AssignmentImpactPreview
{
    public static IReadOnlyList<AssignmentOwnershipChange> Calculate(IEnumerable<LocationOwnershipPath> locations,
        IEnumerable<TerritoryAssignment> before, IEnumerable<TerritoryAssignment> proposed)
    {
        var oldOwners = new EffectiveOwnerResolver(before);
        var newOwners = new EffectiveOwnerResolver(proposed);
        return locations.Select(path => new AssignmentOwnershipChange(path, oldOwners.Resolve(path), newOwners.Resolve(path)))
            .Where(change => !string.Equals(change.Previous?.RepSubject, change.Next?.RepSubject, StringComparison.Ordinal))
            .OrderBy(change => change.Location.LocationName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(change => change.Location.LocationId).ToArray();
    }
}
