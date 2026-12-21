namespace FieldSales.Identity.Services.Clients;

/// <summary>
///     Retrieves OAuth/OIDC clients registered with IdentityServer for display on the Admin console.
/// </summary>
public interface IClientListService
{
    /// <summary>
    ///     Returns a filtered, paged list of clients ordered by client name.
    /// </summary>
    /// <param name="query">
    ///     Filter (optional case-insensitive substring matched against client name or client id)
    ///     and pagination settings (page number and page size).
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<ListResult<ClientListItem>> GetClientsAsync(
        ListQuery query,
        CancellationToken cancellationToken = default);
}