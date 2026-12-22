using System.Security.Claims;
using System.Text.Json;
using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

public sealed class AssignmentTransferStore(DirectoryDbContext db, CoverageReadStore access, CoverageOwnershipReader ownership,
    CoverageStaffProvider staff, AssignmentHistoryWriter history, AssignmentPreviewProofs proofs, TimeProvider clock)
{
    public async Task<TransferReview> ReviewAsync(ClaimsPrincipal actor, string source, CancellationToken ct)
    {
        source = CoverageSubjects.Validate(source, "SourceRepSubject");
        await access.RequireRepAccessAsync(actor, source, ct);
        var identities = await staff.ListAsync(ct);
        return await GeographyTransactions.RunAsync(db, async () =>
        {
            await access.RequireRepAccessAsync(actor, source, ct);
            StaffChoice Person(string subject) => new(subject, CoverageStaffProvider.Find(identities, subject).DisplayName);
            bool headOffice = actor.IsInRole(BusinessRoles.HeadOfficeUser);
            string? manager = headOffice ? null : actor.GetStaffSubject();
            string[] eligibleCandidates = headOffice
                ? identities.Values.Where(row => row.Subject != source && CoverageRules.IsActiveRep(row))
                    .Select(row => row.Subject).ToArray()
                : [];
            var review = await AssignmentImpactInputs.ReadTransferReviewAsync(db, ownership, source, eligibleCandidates, manager, ct);
            var withLine = review.ReportingLines.Select(row => row.RepSubject).ToHashSet(StringComparer.Ordinal);
            var recipients = identities.Values.Where(row => row.Subject != source && CoverageRules.IsActiveRep(row)
                    && withLine.Contains(row.Subject))
                .Select(row => Person(row.Subject)).OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            var unitsByTarget = review.Units.ToDictionary(row => row.Target);
            var children = review.Units.Where(row => row.Parent is not null).ToLookup(row => row.Parent!);
            var held = review.Assignments.ToDictionary(row => row.Target);
            var counts = review.LocationCounts;
            TransferScope Scope(TerritoryAssignment assignment, TransferUnit unit, bool root)
            {
                var holder = root ? null : held.GetValueOrDefault(unit.Target);
                var scopes = root && unit.Target.Level is TerritoryLevel.Region or TerritoryLevel.County
                    ? children[unit.Target].OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(row => Scope(assignment, row, false)).ToArray() : [];
                var names = new List<string>(); var ancestor = unit.Parent;
                while (ancestor is not null) { var next = unitsByTarget[ancestor]; names.Add(next.Name); ancestor = next.Parent; }
                return new(new(assignment.Id, unit.Target), unit.Name, unit.Archived, counts.GetValueOrDefault(unit.Target),
                    holder is null ? null : Person(holder.RepSubject), scopes, string.Join(" · ", names));
            }
            return new TransferReview(Person(source), recipients, review.SourceAssignments
                .Select(row => Scope(row, unitsByTarget[row.Target], true))
                .OrderBy(row => row.Selection.Target.Level).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray());
        }, ct);
    }

    public Task<AssignmentImpactDetails> PreviewAsync(ClaimsPrincipal actor, TransferAssignmentsRequest request, CancellationToken ct) =>
        ExecuteAsync(actor, request, false, ct);
    public Task<AssignmentImpactDetails> SaveAsync(ClaimsPrincipal actor, TransferAssignmentsRequest request, CancellationToken ct) =>
        ExecuteAsync(actor, request, true, ct);

    private async Task<AssignmentImpactDetails> ExecuteAsync(ClaimsPrincipal actor, TransferAssignmentsRequest request, bool save, CancellationToken ct)
    {
        string source = CoverageSubjects.Validate(request.SourceRepSubject, "SourceRepSubject");
        string recipient = CoverageSubjects.Validate(request.ReceivingRepSubject, "ReceivingRepSubject");
        if (request.Selections is not { Count: > 0 and <= 10000 } || request.Selections.Any(row => row is null || row.Target is null))
            throw new CoverageValidationException("Selections", "Select at least one assignment or area.");
        CoverageRules.ValidateReason(request.Reason);
        await access.RequireRepAccessAsync(actor, source, ct); await access.RequireRepAccessAsync(actor, recipient, ct);
        var identities = await staff.ListAsync(ct);
        CoverageStaffProvider.Find(identities, source);
        CoverageStaffProvider.RequireEligible(identities, recipient, BusinessRoles.FieldSalesperson, "ReceivingRepSubject");
        var selections = request.Selections.Distinct().OrderBy(row => row.AssignmentId).ThenBy(row => row.Target.Level).ThenBy(row => row.Target.UnitId).ToArray();
        string command = JsonSerializer.Serialize(new { Action = "Transfer", Source = source, Recipient = recipient, Selections = selections, Reason = request.Reason?.Trim() });
        Guid operation = Guid.NewGuid();
        return await GeographyTransactions.RunAsync(db, async () =>
        {
            await access.RequireRepAccessAsync(actor, source, ct); await access.RequireRepAccessAsync(actor, recipient, ct);
            if (!await db.RepReportingLines.AnyAsync(row => row.RepSubject == recipient, ct))
                throw new CoverageValidationException("ReceivingRepSubject", "Set this rep's reporting line before transferring assignments.");
            Guid[] selectedIds = selections.Select(row => row.AssignmentId).Distinct().ToArray();
            var selectedAssignments = selectedIds.Length == 1
                ? await db.TerritoryAssignments.AsNoTracking().Where(row => row.Id == selectedIds[0]).ToArrayAsync(ct)
                : await db.TerritoryAssignments.AsNoTracking().Where(row => selectedIds.Contains(row.Id)).ToArrayAsync(ct);
            var inputs = await AssignmentImpactInputs.ReadForTargetsAsync(db, ownership, selectedAssignments, source, [source, recipient], ct);
            var units = inputs.Units();
            var unitsByTarget = units.ToDictionary(row => row.Target);
            var plan = AssignmentTransferPlanner.Calculate(units, inputs.Assignments, source, recipient, selections,
                CoverageStaffProvider.Find(identities, recipient).DisplayName);
            var changes = AssignmentImpactPreview.Calculate(inputs.Locations, inputs.Assignments, plan.Assignments);
            var scopedStaff = ScopedStaff(identities, actor.GetStaffSubject()!, source, recipient, inputs.Assignments);
            string fingerprint = inputs.Fingerprint(scopedStaff, CoverageRules.ActingRole(actor));
            var current = inputs.Assignments.ToDictionary(row => row.Id);
            var transferred = plan.Assignments.Where(row => !current.TryGetValue(row.Id, out var old) || old.RepSubject != row.RepSubject)
                .ToArray();
            var preview = new AssignmentImpactDetails(proofs.Issue(actor.GetStaffSubject()!, command, fingerprint), "Transfer",
                "Selected assignments", CoverageStaffProvider.Find(identities, recipient).DisplayName, changes.Count,
                AssignmentImpactDescriber.Describe(changes, identities), TransferNotices: plan.Notices,
                TransferredAssignments: transferred.Select(row => $"{unitsByTarget[row.Target].Name} ({row.Target.Level})")
                    .Order(StringComparer.Ordinal).ToArray());
            if (!save) return preview;
            if (!proofs.Matches(request.PreviewProof, request.Confirmed, actor.GetStaffSubject()!, command, fingerprint))
                throw new CoveragePreviewChangedException(preview);
            await SaveAssignmentsAsync(transferred, current, ct);
            var after = inputs.Owners(plan.Assignments);
            var before = inputs.Owners(); var identitySnapshot = new HistoryStaffSnapshot(actor.GetStaffSubject()!, identities.Values);
            var changedAt = clock.GetUtcNow();
            foreach (var change in changes)
                history.Append(change.Location.LocationId, change.Location.LocationName, before.Owners[change.Location.LocationId],
                    after.Owners[change.Location.LocationId], identitySnapshot, operation,
                    change.Next!.Source.Target.Level == TerritoryLevel.Location ? OwnershipChangeCause.DirectLocationAssignment : OwnershipChangeCause.TerritoryAssignment,
                    changedAt, request.Reason);
            await db.SaveChangesAsync(ct);
            return preview;
        }, ct);
    }

    private async Task SaveAssignmentsAsync(TerritoryAssignment[] transferred,
        IReadOnlyDictionary<Guid, TerritoryAssignment> current, CancellationToken ct)
    {
        // Track only the assignments that change hands; new carve-outs are added.
        Guid[] moving = transferred.Where(row => current.ContainsKey(row.Id)).Select(row => row.Id).ToArray();
        var tracked = moving.Length == 0 ? []
            : await db.TerritoryAssignments.Where(row => moving.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);
        foreach (var row in transferred)
            if (tracked.TryGetValue(row.Id, out var existing)) existing.TransferTo(row.RepSubject);
            else db.TerritoryAssignments.Add(row);
        await db.SaveChangesAsync(ct);
    }

    private static Dictionary<string, StaffDirectoryEntry> ScopedStaff(
        IReadOnlyDictionary<string, StaffDirectoryEntry> identities,
        string actor,
        string source,
        string recipient,
        IEnumerable<TerritoryAssignment> assignments)
    {
        Dictionary<string, StaffDirectoryEntry> scoped = new(StringComparer.Ordinal);
        foreach (string subject in assignments.Select(row => row.RepSubject).Append(actor).Append(source).Append(recipient))
            if (identities.TryGetValue(subject, out var entry))
                scoped[subject] = entry;
        return scoped;
    }
}
