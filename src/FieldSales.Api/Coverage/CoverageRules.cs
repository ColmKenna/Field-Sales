using System.Security.Claims;
using FieldSales.Api.Directory;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

// Rules several Coverage stores share, kept in one place so the copies cannot drift apart.
internal static class CoverageRules
{
    public const int MaximumReasonLength = 1000;
    public const string ReasonMessage = "Enter a reason of up to 1000 characters.";

    /// <summary>A reason as the request sent it: up to 1000 characters once trimmed, and no control
    /// character anywhere, so a trailing line break is refused rather than trimmed away.</summary>
    public static void ValidateReason(string? reason)
    {
        if (reason?.Trim().Length > MaximumReasonLength || reason?.Any(char.IsControl) == true)
            throw new CoverageValidationException("Reason", ReasonMessage);
    }

    /// <summary>A reason as a record stores it: blank means none, otherwise the trimmed text,
    /// which must be up to 1000 characters with no control character.</summary>
    public static string? NormalizeReason(string? reason)
    {
        string? trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is { Length: > MaximumReasonLength } || trimmed?.Any(char.IsControl) == true)
            throw new CoverageValidationException("Reason", ReasonMessage);
        return trimmed;
    }

    /// <summary>The 8-byte row version a page sent back; anything else asks for a reload.</summary>
    public static byte[] ParseVersion(string? value)
    {
        try { var bytes = Convert.FromBase64String(value ?? ""); if (bytes.Length == 8) return bytes; }
        catch (FormatException) { } // Not base64: refused below, like a version of the wrong length.
        throw new CoverageValidationException("Version", "Reload this page before saving.");
    }

    /// <summary>The role the actor is acting in. Head Office wins when the actor has both.</summary>
    public static string ActingRole(ClaimsPrincipal actor) =>
        actor.IsInRole(BusinessRoles.HeadOfficeUser) ? BusinessRoles.HeadOfficeUser : BusinessRoles.SalesManager;

    public static bool IsHeadOffice(ClaimsPrincipal actor) =>
        !string.IsNullOrWhiteSpace(actor.GetStaffSubject()) && actor.IsInRole(BusinessRoles.HeadOfficeUser);

    /// <summary>Shop-level reads are open to any Sales Manager or Head Office User with a staff subject.</summary>
    public static void RequireManagerOrHeadOffice(ClaimsPrincipal actor)
    {
        if (string.IsNullOrWhiteSpace(actor.GetStaffSubject())
            || !actor.IsInRole(BusinessRoles.SalesManager) && !actor.IsInRole(BusinessRoles.HeadOfficeUser))
            throw new CoverageReadForbiddenException();
    }

    /// <summary>The actor's subject and current business roles; no subject is forbidden.</summary>
    public static (string Subject, string[] Roles) Actor(ClaimsPrincipal actor) =>
        (actor.GetStaffSubject() ?? throw new CoverageReadForbiddenException(), BusinessRoles.All.Where(actor.IsInRole).ToArray());

    public static bool IsActiveRep(StaffDirectoryEntry entry) =>
        entry.Available && entry.Roles.Contains(BusinessRoles.FieldSalesperson, StringComparer.Ordinal);

    /// <summary>The reps whose reporting line names this manager.</summary>
    public static IQueryable<string> Team(DirectoryDbContext db, string? manager) =>
        db.RepReportingLines.AsNoTracking().Where(row => row.ManagerSubject == manager).Select(row => row.RepSubject);

    /// <summary>Towns that can take new coverage: the town, its county and its region are all unarchived.</summary>
    public static IQueryable<Town> ActiveTowns(DirectoryDbContext db) =>
        from town in db.Towns.AsNoTracking()
        join county in db.Counties on town.CountyId equals county.Id
        join region in db.Regions on county.RegionId equals region.Id
        where !town.IsArchived && !county.IsArchived && !region.IsArchived
        select town;
}
