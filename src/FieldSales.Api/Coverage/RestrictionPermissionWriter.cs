using FieldSales.Api.Catalogue;
using FieldSales.Directory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

// Appends one grant or removal per rep and keeps the current grants in step. Authorization is the caller's.
public sealed class RestrictionPermissionWriter(CatalogueDbContext db)
{
    public const string ChangedMessage = "This permission changed. Reload before saving.";

    /// <returns>The appended change, or null when the Restriction Group does not exist.</returns>
    public async Task<RestrictionPermissionChange?> ApplyAsync(RestrictionPermissionChangeKind change, string repSubject,
        Guid restrictionGroupId, Guid? expectedLastChangeId, HistoryStaffSnapshot staff, DateTimeOffset changedAt,
        string? reason, CancellationToken ct) =>
        await ApplyManyAsync(change, [new(repSubject, expectedLastChangeId)], restrictionGroupId, staff, changedAt, reason, ct)
            is [var entry] ? entry : null;

    /// <summary>Applies the same change to each selected rep in order, reading the group, the current grants and the
    /// latest changes once. The first rep whose permission changed, or who can't take the change, refuses the batch;
    /// the caller's transaction then rolls back every rep saved before it.</summary>
    /// <returns>The appended changes in selection order, or null when the Restriction Group does not exist.</returns>
    public async Task<IReadOnlyList<RestrictionPermissionChange>?> ApplyManyAsync(RestrictionPermissionChangeKind change,
        IReadOnlyList<PermissionSelection> selections, Guid restrictionGroupId, HistoryStaffSnapshot staff,
        DateTimeOffset changedAt, string? reason, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Restriction permission changes require the caller's write transaction.");
        var group = await db.RestrictionGroups.SingleOrDefaultAsync(item => item.Id == restrictionGroupId, ct);
        if (group is null) return null;
        string[] reps = selections.Select(selection => selection.RepSubject).ToArray();
        var current = await db.RestrictionPermissions
            .Where(item => item.RestrictionGroupId == restrictionGroupId && reps.Contains(item.RepSubject))
            .ToDictionaryAsync(item => item.RepSubject, StringComparer.Ordinal, ct);
        var lastChanges = await RestrictionPermissionChange.Latest(db.RestrictionPermissionChanges
                .Where(item => item.RestrictionGroupId == restrictionGroupId && reps.Contains(item.RepSubject)))
            .Select(item => new { item.RepSubject, item.Id })
            .ToDictionaryAsync(item => item.RepSubject, item => item.Id, StringComparer.Ordinal, ct);
        List<RestrictionPermissionChange> entries = [];
        foreach (var selection in selections)
        {
            var held = current.GetValueOrDefault(selection.RepSubject);
            Guid? lastChangeId = lastChanges.TryGetValue(selection.RepSubject, out var id) ? id : null;
            // The page that asked must still show the current state, and the change must alter it.
            if (lastChangeId != selection.ExpectedLastChangeId || (change == RestrictionPermissionChangeKind.Granted) == (held is not null))
                throw new CoverageConflictException(ChangedMessage);
            // An archived group's permissions grant nothing (MI-45), so it takes no new grants; removal stays possible.
            if (change == RestrictionPermissionChangeKind.Granted && group.IsArchived)
                throw new CoverageValidationException("RestrictionGroupId", "Choose an active Restriction Group.");
            var entry = RestrictionPermissionChange.Capture(change, selection.RepSubject, group, staff, changedAt, reason);
            db.RestrictionPermissionChanges.Add(entry);
            if (held is null) db.RestrictionPermissions.Add(RestrictionPermission.Grant(entry.RepSubject, group.Id));
            else db.RestrictionPermissions.Remove(held);
            // One save per rep: a later rep's refusal rolls back the whole transaction, saved reps included.
            await db.SaveChangesAsync(ct);
            entries.Add(entry);
        }
        return entries;
    }

    public sealed record PermissionSelection(string RepSubject, Guid? ExpectedLastChangeId);
}
