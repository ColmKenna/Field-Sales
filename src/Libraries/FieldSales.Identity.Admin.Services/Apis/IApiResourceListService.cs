namespace FieldSales.Identity.Services.Apis;

/// <summary>
///     Retrieves API resources registered with IdentityServer for display on the Admin console.
/// </summary>
public interface IApiResourceListService
{
    /// <summary>
    ///     Returns a filtered, paged list of API resources ordered by resource name.
    /// </summary>
    /// <param name="query">
    ///     Filter (optional case-insensitive substring matched against resource name or display name)
    ///     and pagination settings (page number and page size).
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<ListResult<ApiResourceListItem>> GetApiResourcesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default);
}