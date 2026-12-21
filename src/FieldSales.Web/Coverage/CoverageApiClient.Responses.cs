using FieldSales.Directory.Contracts;

namespace FieldSales.Web.Coverage;

public sealed partial class CoverageApiClient
{
    /// <summary>Whether a reply is complete and consistent enough to show. A reply type with no checks is refused.</summary>
    private static bool IsUsable(object? value) => value switch
    {
        UnassignedCoveragePage unassigned => ValidUnassigned(unassigned),
        LocationCoverageActions actions => ValidLocationActions(actions),
        LocationCoveragePage location => ValidLocation(location),
        LocationCoverageHistoryPage history => ValidLocationHistory(history),
        RepTerritoryPage territory => ValidTerritory(territory),
        StaffChoice[] staff => ValidStaffChoices(staff),
        TransferReview review => ValidTransferReview(review),
        TransferSourceOptions sources => ValidTransferSources(sources),
        ReportingLinesPage page => ValidReportingLines(page),
        RepReportingLineDetails line => ValidLine(line),
        PermissionRepChoice[] reps => ValidPermissionReps(reps),
        RepPermissionsPage permissions => ValidPermissions(permissions),
        PermissionGroupChoice[] groups => ValidPermissionGroups(groups),
        GroupPermissionsPage permissions => ValidGroupPermissions(permissions),
        CohortPermissionGrantResult granted => ValidCohortChanges(granted.RestrictionGroupId, granted.Changes, RestrictionPermissionChangeKind.Granted),
        CohortPermissionRemovalResult removed => ValidCohortChanges(removed.RestrictionGroupId, removed.Changes, RestrictionPermissionChangeKind.Removed),
        RestrictionPermissionChangeDetails change => ValidPermissionChange(change),
        AssignmentImpactDetails preview => ValidPreview(preview),
        AssignmentReviewOptions options => ValidReviewOptions(options),
        _ => false
    };

    private static bool ValidTransferSources(TransferSourceOptions sources) => ValidChoice(sources.ReceivingRep) && sources.GivingReps is not null
        && sources.GivingReps.All(row => ValidChoice(row) && row.Subject != sources.ReceivingRep.Subject)
        && sources.GivingReps.Select(row => row.Subject).Distinct(StringComparer.Ordinal).Count() == sources.GivingReps.Count;

    private static bool ValidStaffChoices(IReadOnlyList<StaffChoice> choices) => choices.All(ValidChoice);

    private static bool ValidReportingLines(ReportingLinesPage page) => page.Reps is not null && page.Managers is not null && page.Lines is not null
        && ValidStaffChoices(page.Reps) && ValidStaffChoices(page.Managers)
        && page.Lines.All(row => row is not null && ValidLine(row.Line) && !string.IsNullOrWhiteSpace(row.RepName)
            && !string.IsNullOrWhiteSpace(row.ManagerName));

    private static bool ValidPermissionReps(PermissionRepChoice[] reps) => reps.All(row => row is not null && ValidChoice(row.Rep))
        && reps.Select(row => row.Rep.Subject).Distinct(StringComparer.Ordinal).Count() == reps.Length;

    private static bool ValidPermissionGroups(PermissionGroupChoice[] groups) => groups.All(ValidPermissionGroup)
        && groups.Select(row => row.RestrictionGroupId).Distinct().Count() == groups.Length;

    private static bool ValidReviewOptions(AssignmentReviewOptions options) => options.Reps is not null && options.Targets is not null && options.Assignments is not null
        && ValidStaffChoices(options.Reps)
        && options.Targets.All(ValidTargetChoice)
        && options.Targets.Select(row => row.Target).Distinct().Count() == options.Targets.Count
        && options.Assignments.All(ValidAssignedTerritory);

    private static bool ValidTargetChoice(CoverageTargetChoice? row) => row is not null
        && ValidTerritoryTarget(row.Target) && !string.IsNullOrWhiteSpace(row.Name) && !string.IsNullOrWhiteSpace(row.Label)
        && (row.Holder is null || row.Holder.AssignmentId != Guid.Empty && ValidChoice(row.Holder.Rep));

    private static bool ValidAssignedTerritory(AssignedTerritoryDetails? row) => row is not null && row.Assignment is not null
        && row.Assignment.Id != Guid.Empty && !string.IsNullOrWhiteSpace(row.Name) && !string.IsNullOrWhiteSpace(row.Assignment.Version);

    private static bool ValidPreview(AssignmentImpactDetails value) => !string.IsNullOrWhiteSpace(value.Proof)
        && value.Action is "Add" or "Remove" or "Transfer" && !string.IsNullOrWhiteSpace(value.TargetName) && !string.IsNullOrWhiteSpace(value.RepName)
        && ValidTransferPreviewDetails(value)
        && value.ChangedLocations >= 0 && value.Groups is not null
        && value.Groups.All(ValidImpactGroup)
        && value.Groups.Sum(group => group.Locations.Count) == value.ChangedLocations
        && value.Groups.SelectMany(group => group.Locations).Select(row => row.LocationId).Distinct().Count() == value.ChangedLocations;

    private static bool ValidTransferPreviewDetails(AssignmentImpactDetails value) => value.Action != "Transfer"
        || value.TransferNotices is not null && value.TransferNotices.All(row => !string.IsNullOrWhiteSpace(row))
        && value.TransferredAssignments is { Count: > 0 } && value.TransferredAssignments.All(row => !string.IsNullOrWhiteSpace(row));

    private static bool ValidImpactGroup(AssignmentImpactGroup? group) => group is not null
        && !string.IsNullOrWhiteSpace(group.Sentence) && group.Locations is { Count: > 0 }
        && group.Locations.All(ValidImpactLocation);

    private static bool ValidImpactLocation(ImpactLocationDetails? row) => row is not null
        && row.LocationId != Guid.Empty && !string.IsNullOrWhiteSpace(row.Name)
        && ValidOwner(row.PreviousOwner) && ValidOwner(row.NewOwner);

    private static bool ValidLocation(LocationCoveragePage? location) => location is not null
        && location.LocationId != Guid.Empty && !string.IsNullOrWhiteSpace(location.Name)
        && location.TownId != Guid.Empty && !string.IsNullOrWhiteSpace(location.TownName)
        && location.OtherUnassignedLocations >= 0 && ValidOwner(location.Owner)
        && (location.Owner is null || location.Owner.Source.Level switch
        {
            TerritoryLevel.Location => location.Owner.Source.UnitId == location.LocationId,
            TerritoryLevel.Town => location.Owner.Source.UnitId == location.TownId,
            _ => true
        });

    private static bool ValidLocationActions(LocationCoverageActions actions) => ValidLocation(actions.Location)
        && (actions.Location.Owner is null
            ? actions.SourceAssignmentId is null && actions.SourceLocations == 0 && !actions.CanTransferSource
                && actions.CanAssignTown == actions.CanChangeShop
            : actions.SourceAssignmentId is { } id && id != Guid.Empty && actions.SourceLocations > 0
                && !actions.CanAssignTown && (actions.Location.Owner.Source.Level != TerritoryLevel.Location
                    || actions.SourceLocations == 1 && !actions.CanTransferSource));

    private static bool ValidUnassigned(UnassignedCoveragePage page)
    {
        if (page.Towns is null) return false;
        HashSet<Guid> towns = [], locations = [];
        foreach (var town in page.Towns)
        {
            if (town is null || town.Id == Guid.Empty || !towns.Add(town.Id) || string.IsNullOrWhiteSpace(town.Name)
                || string.IsNullOrWhiteSpace(town.CountyName) || string.IsNullOrWhiteSpace(town.RegionName)
                || town.Locations is not { Count: > 0 }) return false;
            foreach (var row in town.Locations)
            {
                if (row is null || row.CustomerId == Guid.Empty || string.IsNullOrWhiteSpace(row.CustomerName)
                    || row.Actions is null || !ValidLocationActions(row.Actions) || row.Actions.Location.Owner is not null
                    || row.Actions.Location.TownId != town.Id || row.Actions.Location.TownName != town.Name
                    || row.Actions.Location.OtherUnassignedLocations != town.Locations.Count - 1
                    || !locations.Add(row.Actions.Location.LocationId)) return false;
            }
        }
        return true;
    }

    private static bool ValidTransferReview(TransferReview value) => ValidChoice(value.SourceRep)
        && value.ReceivingReps is not null && value.ReceivingReps.All(rep => ValidChoice(rep) && rep.Subject != value.SourceRep.Subject)
        && value.ReceivingReps.Select(row => row.Subject).Distinct(StringComparer.Ordinal).Count() == value.ReceivingReps.Count
        && value.Assignments is not null && value.Assignments.All(row => ValidTransferScope(row, null) && row.AssignedTo is null)
        && value.Assignments.Select(row => row.Selection.AssignmentId).Distinct().Count() == value.Assignments.Count;

    private static bool ValidTransferScope(TransferScope? value, TransferScope? parent) => value is not null
        && value.Selection is { } selection && selection.AssignmentId != Guid.Empty && ValidTerritoryTarget(selection.Target)
        && !string.IsNullOrWhiteSpace(value.Name) && value.Context is not null && value.Locations >= 0
        && (value.AssignedTo is null || ValidChoice(value.AssignedTo))
        && value.Children is not null
        && ValidTransferScopeHierarchy(value, parent)
        && ValidTransferScopeChildren(value);

    private static bool ValidTransferScopeHierarchy(TransferScope value, TransferScope? parent)
    {
        var selection = value.Selection;
        var target = selection.Target;
        return (parent is null || value.Children.Count == 0 && selection.AssignmentId == parent.Selection.AssignmentId
                && (int)target.Level == (int)parent.Selection.Target.Level + 1)
            && (target.Level is TerritoryLevel.Region or TerritoryLevel.County || value.Children.Count == 0);
    }

    private static bool ValidTransferScopeChildren(TransferScope value) => value.Children.All(child => ValidTransferScope(child, value))
        && value.Children.Select(child => child.Selection.Target).Distinct().Count() == value.Children.Count
        && (value.Children.Count == 0 || value.Children.Sum(child => (long)child.Locations) == value.Locations);

    private static bool ValidTerritory(RepTerritoryPage value) => ValidChoice(value.Rep)
        && (value.Manager is null || ValidChoice(value.Manager)) && value.PrimaryLocations >= 0 && value.Assignments is not null
        && value.Assignments.All(row => ValidTerritoryAssignment(row, value.Rep.Subject))
        && value.Assignments.Select(row => row.Assignment.Assignment.Id).Distinct().Count() == value.Assignments.Count
        && value.PrimaryLocations <= value.Assignments.Sum(row => (long)row.Locations);

    private static bool ValidTerritoryAssignment(RepTerritoryAssignment? row, string repSubject) => row is not null
        && row.Assignment is not null && row.Assignment.Assignment is { } assignment
        && assignment.Id != Guid.Empty && assignment.RepSubject == repSubject && !string.IsNullOrWhiteSpace(assignment.Version)
        && ValidTerritoryTarget(assignment.Target) && !string.IsNullOrWhiteSpace(row.Assignment.Name)
        && row.Context is not null && row.Locations >= 0
        && ValidCarveOuts(row.CarveOuts, repSubject, row.Locations)
        && ValidTerritoryTowns(row, assignment.Target.Level, repSubject)
        && ValidTerritoryCounties(row.Counties, assignment.Target.Level);

    private static bool ValidTerritoryTowns(RepTerritoryAssignment row, TerritoryLevel level, string repSubject) => row.Towns is not null
        && (level == TerritoryLevel.County || row.Towns.Count == 0)
        && row.Towns.All(town => ValidTerritoryTown(town, repSubject))
        && row.Towns.Select(town => town.Id).Distinct().Count() == row.Towns.Count
        && (level != TerritoryLevel.County || row.Towns.Sum(town => (long)town.Locations) == row.Locations);

    private static bool ValidTerritoryTown(TerritoryTown? town, string repSubject) => town is not null
        && town.Id != Guid.Empty && !string.IsNullOrWhiteSpace(town.Name) && town.Locations >= 0
        && (town.AssignedTo is null || ValidChoice(town.AssignedTo) && town.AssignedTo.Subject != repSubject)
        && ValidCarveOuts(town.CarveOuts, repSubject, town.Locations);

    private static bool ValidTerritoryCounties(IReadOnlyList<string>? counties, TerritoryLevel level) =>
        (level == TerritoryLevel.Region || counties is null or { Count: 0 })
        && (counties is null || counties.All(name => !string.IsNullOrWhiteSpace(name)));

    private static bool ValidTerritoryTarget(TerritoryTarget? target) => target is not null
        && Enum.IsDefined(target.Level) && target.UnitId != Guid.Empty;

    private static bool ValidCarveOuts(IReadOnlyList<TerritoryCarveOut>? rows, string rep, int count) => rows is not null
        && rows.All(row => row is not null && ValidChoice(row.Rep) && row.Rep.Subject != rep && row.Locations > 0)
        && rows.Select(row => row.Rep.Subject).Distinct(StringComparer.Ordinal).Count() == rows.Count
        && rows.Sum(row => (long)row.Locations) <= count;

    private static bool ValidOwner(ImpactOwnerDetails? owner) => owner is null || ValidChoice(owner.Rep)
        && owner.Source is not null && Enum.IsDefined(owner.Source.Level) && owner.Source.UnitId != Guid.Empty && !string.IsNullOrWhiteSpace(owner.SourceName);

    private static bool ValidChoice(StaffChoice? value) => value is not null && !string.IsNullOrWhiteSpace(value.Subject) && !string.IsNullOrWhiteSpace(value.Name);

    private static bool ValidLine(RepReportingLineDetails? value) => value is not null && !string.IsNullOrWhiteSpace(value.RepSubject)
        && !string.IsNullOrWhiteSpace(value.ManagerSubject) && !string.IsNullOrWhiteSpace(value.Version);

    private static bool ValidLocationHistory(LocationCoverageHistoryPage page)
    {
        if (page.LocationId == Guid.Empty || string.IsNullOrWhiteSpace(page.Name) || string.IsNullOrWhiteSpace(page.TownName)
            || page.Entries is null) return false;
        long previousSequence = long.MaxValue;
        HashSet<Guid> ids = [];
        foreach (var row in page.Entries)
        {
            if (row is null || row.Id == Guid.Empty || !ids.Add(row.Id) || row.Sequence <= 0 || row.Sequence >= previousSequence
                || row.OperationId == Guid.Empty || row.LocationId != page.LocationId || string.IsNullOrWhiteSpace(row.LocationName)
                || row.ChangedAt == default || !ValidIdentity(row.Actor) || !Enum.IsDefined(row.Cause)
                || !ValidHistoryOwner(row.PreviousOwner, page.LocationId) || !ValidHistoryOwner(row.NewOwner, page.LocationId)
                || row.PreviousOwner?.Rep.Subject == row.NewOwner?.Rep.Subject || string.IsNullOrWhiteSpace(row.Display)) return false;
            previousSequence = row.Sequence;
        }
        return true;
    }

    private static bool ValidIdentity(HistoryIdentityDetails? value) => value is not null
        && !string.IsNullOrWhiteSpace(value.Subject) && !string.IsNullOrWhiteSpace(value.DisplayName);

    // The latest change decides the state, so a page whose rows disagree with their own record is refused.
    private static bool ValidPermissions(RepPermissionsPage page) => ValidChoice(page.Rep) && page.Groups is not null
        && page.Groups.All(row => row is not null && row.RestrictionGroupId != Guid.Empty && !string.IsNullOrWhiteSpace(row.Name)
            && (row.LastChange is null ? !row.Granted : ValidPermissionChange(row.LastChange)
                && row.LastChange.Rep.Subject == page.Rep.Subject && row.LastChange.RestrictionGroupId == row.RestrictionGroupId
                && row.Granted == (row.LastChange.Change == RestrictionPermissionChangeKind.Granted))
            && (!row.Archived || row.Granted) && !(row.CanGrant && row.CanRemove)
            && (!row.CanGrant || page.CanChange && page.Active && !row.Granted && !row.Archived)
            && (!row.CanRemove || page.CanChange && row.Granted))
        && page.Groups.Select(row => row.RestrictionGroupId).Distinct().Count() == page.Groups.Count;

    private static bool ValidPermissionChange(RestrictionPermissionChangeDetails? value) => value is not null
        && value.Id != Guid.Empty && value.Sequence > 0 && ValidIdentity(value.Rep) && value.RestrictionGroupId != Guid.Empty
        && !string.IsNullOrWhiteSpace(value.RestrictionGroupName) && Enum.IsDefined(value.Change) && value.ChangedAt != default
        && ValidIdentity(value.Actor) && value.Actor.Subject != value.Rep.Subject && !string.IsNullOrWhiteSpace(value.Display);

    private static bool ValidPermissionGroup(PermissionGroupChoice? value) => value is not null
        && value.RestrictionGroupId != Guid.Empty && !string.IsNullOrWhiteSpace(value.Name);

    private static bool ValidGroupPermissions(GroupPermissionsPage page) => ValidPermissionGroup(page.Group) && page.Reps is not null
        && page.Reps.All(row => row is not null && ValidChoice(row.Rep)
            && (row.Active || row.Granted)
            && (row.LastChange is null ? !row.Granted : ValidPermissionChange(row.LastChange)
                && row.LastChange.Rep.Subject == row.Rep.Subject && row.LastChange.RestrictionGroupId == page.Group.RestrictionGroupId
                && row.Granted == (row.LastChange.Change == RestrictionPermissionChangeKind.Granted))
            && !(row.CanGrant && row.CanRemove) && (!row.CanRemove || row.Granted)
            && (!row.CanGrant || row.Active && !row.Granted && !page.Group.Archived))
        && page.Reps.Select(row => row.Rep.Subject).Distinct(StringComparer.Ordinal).Count() == page.Reps.Count;

    private static bool ValidCohortChanges(Guid group, IReadOnlyList<RestrictionPermissionChangeDetails>? changes,
        RestrictionPermissionChangeKind change) => group != Guid.Empty
        && changes is { Count: > 0 } && changes.All(row => ValidPermissionChange(row)
            && row.RestrictionGroupId == group && row.Change == change)
        && changes.Select(row => row.Id).Distinct().Count() == changes.Count
        && changes.Select(row => row.Sequence).Distinct().Count() == changes.Count
        && changes.Select(row => row.Rep.Subject).Distinct(StringComparer.Ordinal).Count() == changes.Count
        && changes.Select(row => row.Actor).Distinct().Count() == 1
        && changes.Select(row => row.ChangedAt).Distinct().Count() == 1;

    private static bool ValidHistoryOwner(HistoryOwnerDetails? value, Guid locationId) => value is null
        || ValidIdentity(value.Rep) && value.Source is { Target: { } target } source && source.AssignmentId != Guid.Empty
        && Enum.IsDefined(target.Level) && target.UnitId != Guid.Empty && !string.IsNullOrWhiteSpace(source.Name)
        && (target.Level != TerritoryLevel.Location || target.UnitId == locationId);
}
