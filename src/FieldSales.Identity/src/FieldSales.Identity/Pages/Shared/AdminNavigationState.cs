namespace FieldSales.Identity.Pages.Shared;

/// <summary>
///     Which sidebar section the current request belongs to. Matched on the Razor Pages
///     route rather than the title, because titles vary per sub-page, and on segment
///     boundaries, so "/Admin/Apis" does not also light up on "/Admin/ApiScopes".
/// </summary>
public sealed class AdminNavigationState(string? currentPage)
{
    private readonly string currentPage = currentPage ?? string.Empty;

    public bool IsActiveSection(string sectionPrefix) =>
        currentPage.Length > 0 &&
        (currentPage.Equals(sectionPrefix, StringComparison.OrdinalIgnoreCase) ||
         currentPage.StartsWith(sectionPrefix + "/", StringComparison.OrdinalIgnoreCase));

    public string ItemClass(string sectionPrefix) =>
        IsActiveSection(sectionPrefix) ? "nav-item active" : "nav-item";

    /// <summary>
    ///     The sidebar link's aria-current (WCAG 2.2 SC 1.3.1, 4.1.2): "page" on the section's own list page, "true"
    ///     on a page inside the section, and null (no attribute) elsewhere, so the highlight is also announced.
    /// </summary>
    public string? AriaCurrent(string sectionPrefix) =>
        !IsActiveSection(sectionPrefix) ? null
        : currentPage.Equals(sectionPrefix + "/Index", StringComparison.OrdinalIgnoreCase) ? "page"
        : "true";
}
