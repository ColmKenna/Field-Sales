using System.Collections.Concurrent;
using FieldSales.StaffAccess;

namespace FieldSales.Web.Tests;

public sealed class TestStaffRoleLookup : IStaffRoleLookup
{
    private readonly ConcurrentDictionary<string, string[]> _roles = new(StringComparer.Ordinal);

    public bool Unavailable { get; set; }

    public void SetRoles(string subject, params string[] roles) => _roles[subject] = roles;

    public Task<StaffRoleLookupResult> GetRolesAsync(
        string accessToken, string subject, CancellationToken cancellationToken)
    {
        if (Unavailable) throw new HttpRequestException("Test identity host is unavailable.");
        return Task.FromResult(_roles.TryGetValue(subject, out string[]? roles)
            ? StaffRoleLookupResult.Found(roles)
            : StaffRoleLookupResult.Rejected);
    }
}
