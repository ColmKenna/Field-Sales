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
    /// latest changes once. All selections are validated before any entity is staged, then persisted in a single
    /// <see cref="DbContext.SaveChangesAsync(CancellationToken)"/> call within the caller's transaction.</summary>
    /// <returns>The appended changes in selection order, or null when the Restriction Group does not exist.</returns>
    public async Task<IReadOnlyList<RestrictionPermissionChange>?> ApplyManyAsync(RestrictionPermissionChangeKind change,
        IReadOnlyList<PermissionSelection> selections, Guid restrictionGroupId, HistoryStaffSnapshot staff,
        DateTimeOffset changedAt, string? reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(selections);
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Restriction permission changes require the caller's write transaction.");
        var group = await db.RestrictionGroups.SingleOrDefaultAsync(item => item.Id == restrictionGroupId, ct);
        if (group is null) return null;
        if (selections.Count == 0) return [];
        string[] reps = selections.Select(selection => selection.RepSubject).ToArray();
        if (reps.Distinct(StringComparer.Ordinal).Count() != reps.Length)
            throw new CoverageValidationException("Reps", "Select each rep only once.");
        var current = await db.RestrictionPermissions
            .Where(item => item.RestrictionGroupId == restrictionGroupId && reps.Contains(item.RepSubject))
            .ToDictionaryAsync(item => item.RepSubject, StringComparer.Ordinal, ct);
        var lastChanges = await RestrictionPermissionChange.Latest(db.RestrictionPermissionChanges
                .Where(item => item.RestrictionGroupId == restrictionGroupId && reps.Contains(item.RepSubject)))
            .Select(item => new { item.RepSubject, item.Id })
            .ToDictionaryAsync(item => item.RepSubject, item => item.Id, StringComparer.Ordinal, ct);
        List<RestrictionPermissionChange> entries = new(selections.Count);
        List<RestrictionPermission> grantsToAdd = [];
        List<RestrictionPermission> grantsToRemove = [];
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
            entries.Add(entry);
            if (held is null) grantsToAdd.Add(RestrictionPermission.Grant(entry.RepSubject, group.Id));
            else grantsToRemove.Add(held);
        }
        if (entries.Count > 0)
        {
            db.RestrictionPermissionChanges.AddRange(entries);
            if (grantsToAdd.Count > 0) db.RestrictionPermissions.AddRange(grantsToAdd);
            if (grantsToRemove.Count > 0) db.RestrictionPermissions.RemoveRange(grantsToRemove);
            await db.SaveChangesAsync(ct);
        }
        return entries;
    }

    public sealed record PermissionSelection(string RepSubject, Guid? ExpectedLastChangeId);
}
