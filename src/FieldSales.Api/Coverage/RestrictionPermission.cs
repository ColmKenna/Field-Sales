using System.Diagnostics.CodeAnalysis;

namespace FieldSales.Api.Coverage;

// A rep's current grant for one Restriction Group, present only while it is held. It lives in
// CatalogueDb beside the groups, so retirement counts and delete protection share one transaction.
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Domain entity representing a rep's restriction-group permission, not a CAS IPermission.")]
public sealed class RestrictionPermission
{
    private RestrictionPermission() { }
    public string RepSubject { get; private set; } = "";
    public Guid RestrictionGroupId { get; private set; }

    internal static RestrictionPermission Grant(string repSubject, Guid restrictionGroupId) =>
        new() { RepSubject = repSubject, RestrictionGroupId = restrictionGroupId };
}
