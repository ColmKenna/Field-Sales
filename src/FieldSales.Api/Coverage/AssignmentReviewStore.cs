using System.Security.Claims;
using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

public sealed class AssignmentReviewStore(DirectoryDbContext db, CoverageReadStore access, ReportingLineStore reporting,
    CoverageOwnershipReader ownership, CoverageStaffProvider staff)
{
    public async Task<AssignmentReviewOptions> OptionsAsync(ClaimsPrincipal actor, string? rep, CancellationToken ct)
    {
        // One directory list and one snapshot: the reps, the rep's assignments and the targets must agree.
        var identities = await staff.ListAsync(ct);
        return await GeographyTransactions.RunAsync(db, async () =>
        {
            var reps = await reporting.RepsInTransactionAsync(actor, identities, ct);
            var assignments = string.IsNullOrEmpty(rep) ? [] : await access.ListAssignmentsInTransactionAsync(actor, rep, ct);
            var regions = (await db.Regions.AsNoTracking().Where(row => !row.IsArchived).ToArrayAsync(ct)).ToDictionary(row => row.Id);
            var counties = (await (from county in db.Counties.AsNoTracking()
                join region in db.Regions on county.RegionId equals region.Id
                where !county.IsArchived && !region.IsArchived select county).ToArrayAsync(ct)).ToDictionary(row => row.Id);
            var towns = await CoverageRules.ActiveTowns(db).ToArrayAsync(ct);
            var locations = await ownership.ActivePaths().ToArrayAsync(ct);
            var targets = regions.Values.Select(row => new CoverageTargetChoice(new(TerritoryLevel.Region, row.Id), row.Name, $"{row.Name} (Region)"))
                .Concat(counties.Values.Select(row => new CoverageTargetChoice(new(TerritoryLevel.County, row.Id), row.Name,
                    $"{row.Name} (County) · {regions[row.RegionId].Name}")))
                .Concat(towns.Select(row => new CoverageTargetChoice(new(TerritoryLevel.Town, row.Id), row.Name,
                    $"{row.Name} (Town) · {counties[row.CountyId].Name}")))
                .Concat(locations.Select(row => new CoverageTargetChoice(new(TerritoryLevel.Location, row.LocationId), row.LocationName,
                    $"{row.LocationName} (Location) · {row.TownName}, {row.CountyName}")))
                .OrderBy(row => row.Target.Level).ThenBy(row => row.Label, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Target.UnitId).ToArray();
            if (!string.IsNullOrEmpty(rep))
            {
                var held = (await db.TerritoryAssignments.AsNoTracking().ToArrayAsync(ct)).ToDictionary(row => row.Target);
                var team = (await CoverageRules.Team(db, actor.GetStaffSubject()).ToArrayAsync(ct)).ToHashSet(StringComparer.Ordinal);
                bool headOffice = actor.IsInRole(BusinessRoles.HeadOfficeUser);
                string Name(string subject) => CoverageStaffProvider.Find(identities, subject).DisplayName;
                targets = targets.Where(row => !held.TryGetValue(row.Target, out var holder) || headOffice || team.Contains(holder.RepSubject))
                    .Select(row => held.TryGetValue(row.Target, out var holder)
                        ? row with { Holder = new(holder.Id, new(holder.RepSubject, Name(holder.RepSubject))),
                            Label = $"{row.Name} — {Name(holder.RepSubject)}'s · {row.Label}" }
                        : row).ToArray();
            }
            return new AssignmentReviewOptions(reps, targets, assignments);
        }, ct);
    }

    public async Task<TransferSourceOptions> SourcesAsync(ClaimsPrincipal actor, string recipient, CancellationToken ct)
    {
        recipient = CoverageSubjects.Validate(recipient, "ReceivingRepSubject");
        await access.RequireRepAccessAsync(actor, recipient, ct);
        var identities = await staff.ListAsync(ct);
        CoverageStaffProvider.RequireEligible(identities, recipient, BusinessRoles.FieldSalesperson, "ReceivingRepSubject");
        return await GeographyTransactions.RunAsync(db, async () =>
        {
            await access.RequireRepAccessAsync(actor, recipient, ct);
            if (!await db.RepReportingLines.AnyAsync(row => row.RepSubject == recipient, ct))
                throw new CoverageValidationException("ReceivingRepSubject", "Set this rep's reporting line before transferring assignments.");
            var team = (await CoverageRules.Team(db, actor.GetStaffSubject()).ToArrayAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var subjects = await db.TerritoryAssignments.Select(row => row.RepSubject).Distinct().ToArrayAsync(ct);
            StaffChoice Person(string subject) => new(subject, CoverageStaffProvider.Find(identities, subject).DisplayName);
            var sources = subjects.Where(subject => subject != recipient && (actor.IsInRole(BusinessRoles.HeadOfficeUser)
                    || team.Contains(subject))).Select(Person)
                .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Subject, StringComparer.Ordinal).ToArray();
            return new TransferSourceOptions(Person(recipient), sources);
        }, ct);
    }
}
