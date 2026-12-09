using FieldSales.StaffAccess;
using System.Security.Claims;
using FieldSales.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Web.Security;

public sealed record StaffArea(string Key, string Role, string Label, string Description, string Route);

public static class StaffAreas
{
    public const string Rep = "rep";
    public const string Manager = "manager";
    public const string HeadOffice = "head-office";

    public static IReadOnlyList<StaffArea> All { get; } =
    [
        new(Rep, StaffRoles.FieldSalesperson, "Field sales", "Visit customers and manage your sales work.", "/Rep"),
        new(Manager, StaffRoles.SalesManager, "Sales manager", "Review and support your sales team.", "/Manager"),
        new(HeadOffice, StaffRoles.HeadOfficeUser, "Head office", "Access head office sales tools.", "/HeadOffice")
    ];

    public static IReadOnlyList<StaffArea> PermittedTo(ClaimsPrincipal user) =>
        All.Where(area => user.IsInRole(area.Role)).ToArray();

    public static StaffArea? Find(string? key) =>
        All.FirstOrDefault(area => string.Equals(area.Key, key, StringComparison.Ordinal));

    public static StaffArea? ForLocalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith('/') || url.StartsWith("//", StringComparison.Ordinal))
            return null;
        string path = url.Split(['?', '#'], 2)[0].TrimEnd('/');
        return All.FirstOrDefault(area => string.Equals(path, area.Route, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(area.Route + "/", StringComparison.OrdinalIgnoreCase));
    }
}

public enum StaffLandingStatus { Direct, Choose, Denied }
public sealed record StaffLanding(StaffLandingStatus Status, IReadOnlyList<StaffArea> Areas, string? Route = null);

public class StaffAreaService(IServiceProvider services, TimeProvider clock)
{
    // Resolved only when there is a staff subject: pages and cookie validation use this service for anonymous and
    // subject-less principals, which must not open a database context.
    private StaffWebDbContext Db => services.GetRequiredService<StaffWebDbContext>();

    public async Task<StaffLanding> ResolveLandingAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        IReadOnlyList<StaffArea> permitted = StaffAreas.PermittedTo(user);
        string? remembered = await GetLastPermittedAreaAsync(user, cancellationToken);
        if (remembered is not null) return new(StaffLandingStatus.Direct, permitted, remembered);
        return permitted.Count switch
        {
            0 => new(StaffLandingStatus.Denied, permitted),
            1 => new(StaffLandingStatus.Direct, permitted, permitted[0].Route),
            _ => new(StaffLandingStatus.Choose, permitted)
        };
    }

    public virtual async Task ClearUnpermittedAreaAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        string? subject = user.GetStaffSubject();
        if (string.IsNullOrWhiteSpace(subject)) return;

        StaffAreaPreference? preference = await Db.StaffAreaPreferences.FindAsync([subject], cancellationToken);
        if (preference is null) return;
        StaffArea? area = StaffAreas.Find(preference.Area);
        if (area is not null && user.IsInRole(area.Role)) return;

        Db.StaffAreaPreferences.Remove(preference);
        await Db.SaveChangesAsync(cancellationToken);
    }

    public async Task<string?> GetLastPermittedAreaAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        string? subject = user.GetStaffSubject();
        if (string.IsNullOrWhiteSpace(subject)) return null;

        StaffArea? area = StaffAreas.Find(await RememberedKeyAsync(subject, cancellationToken));
        return area is not null && user.IsInRole(area.Role) ? area.Route : null;
    }

    /// <summary>Remembers the area the person opened, so the next sign-in lands there. Revisiting the remembered area writes
    /// nothing; <see cref="StaffAreaPreference.UpdatedUtc"/> is when the area last changed.</summary>
    public async Task<bool> RememberAreaAsync(ClaimsPrincipal user, string key, CancellationToken cancellationToken)
    {
        StaffArea? area = StaffAreas.Find(key);
        string? subject = user.GetStaffSubject();
        if (area is null || string.IsNullOrWhiteSpace(subject) || !user.IsInRole(area.Role)) return false;

        string? remembered = await RememberedKeyAsync(subject, cancellationToken);
        if (remembered == area.Key) return true;

        DateTimeOffset now = clock.GetUtcNow();
        if (remembered is not null)
        {
            await SetAreaAsync(subject, area.Key, now, cancellationToken);
            return true;
        }

        Db.StaffAreaPreferences.Add(new StaffAreaPreference { SubjectId = subject, Area = area.Key, UpdatedUtc = now });
        try
        {
            await Db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two first visits at once: the other request saved this person's preference first, so replace it.
            Db.ChangeTracker.Clear();
            if (await SetAreaAsync(subject, area.Key, now, cancellationToken) == 0) throw;
        }
        return true;
    }

    private Task<string?> RememberedKeyAsync(string subject, CancellationToken cancellationToken) =>
        Db.StaffAreaPreferences.AsNoTracking()
            .Where(preference => preference.SubjectId == subject)
            .Select(preference => preference.Area)
            .SingleOrDefaultAsync(cancellationToken);

    private Task<int> SetAreaAsync(string subject, string area, DateTimeOffset now, CancellationToken cancellationToken) =>
        Db.StaffAreaPreferences.Where(preference => preference.SubjectId == subject)
            .ExecuteUpdateAsync(set => set
                .SetProperty(preference => preference.Area, area)
                .SetProperty(preference => preference.UpdatedUtc, now), cancellationToken);
}
