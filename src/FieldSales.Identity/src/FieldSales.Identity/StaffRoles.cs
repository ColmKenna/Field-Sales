using FieldSales.Identity.Data;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity;

/// <summary>A staff account's current business roles, read for every role check the apps make (current roles, staff directory).
/// </summary>
internal static class StaffRoles
{
    /// <summary>The business roles of the account whose id is exactly <paramref name="subject"/>, in ordinal order; null when no
    /// such account exists or it is locked out at <paramref name="now"/>.</summary>
    /// <remarks>One untracked query for the account and its roles, read on every request so a removed role or a lockout takes
    /// effect at once. Lockout follows Identity's rule: enabled, with an end still to come. Identity may use a case-insensitive
    /// collation, so the subject is matched exactly here.</remarks>
    public static async Task<string[]?> ReadActiveAsync(ApplicationDbContext db, string subject, DateTimeOffset now,
        CancellationToken ct)
    {
        var rows = await (from user in db.Users.AsNoTracking()
                          where user.Id == subject
                          join link in db.UserRoles on user.Id equals link.UserId into links
                          from link in links.DefaultIfEmpty()
                          join role in db.Roles on link.RoleId equals role.Id into roles
                          from role in roles.DefaultIfEmpty()
#pragma warning disable IDE0031 // Expression trees cannot use null-propagating operator (CS8072)
                          select new { user.Id, user.LockoutEnabled, user.LockoutEnd, Role = role == null ? null : role.Name })
#pragma warning restore IDE0031
            .ToArrayAsync(ct);
        var account = rows.Where(row => string.Equals(row.Id, subject, StringComparison.Ordinal)).ToArray();
        if (account.Length == 0 || account[0] is { LockoutEnabled: true, LockoutEnd: { } end } && end >= now) return null;
        return [.. account.Select(row => row.Role).OfType<string>().Where(BusinessRoles.Contains)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }
}
