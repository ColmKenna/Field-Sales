using System.Net;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Catalogue;

public enum ReleaseReplayStatus { Replayed, Missing, NotRefused, Unavailable }

/// <summary>Releases to the warehouse that aren't confirmed (WI-067, T-7.1.1), through the Field Sales API's
/// <c>/ordering/releases</c>.</summary>
public sealed partial class CatalogueApiClient
{
    public Task<CatalogueReadResult<IReadOnlyList<OrderReleaseListItem>>> ReadReleasesAsync(CancellationToken cancellationToken) =>
        ReadAsync<IReadOnlyList<OrderReleaseListItem>>(OrderReleaseContract.ReleasesPath, cancellationToken);

    /// <summary>Sends a refused release again under the same release id.</summary>
    public async Task<ReleaseReplayStatus> ReplayReleaseAsync(Guid releaseId, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, OrderReleaseContract.ReplayPath(releaseId), null,
            cancellationToken);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent => ReleaseReplayStatus.Replayed,
            HttpStatusCode.NotFound => ReleaseReplayStatus.Missing,
            HttpStatusCode.Conflict => ReleaseReplayStatus.NotRefused,
            _ => ReleaseReplayStatus.Unavailable
        };
    }
}
