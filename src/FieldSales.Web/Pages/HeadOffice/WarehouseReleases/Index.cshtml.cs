using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.WarehouseReleases;

/// <summary>Warehouse releases that aren't confirmed (WI-067, T-7.1.1): the ones the warehouse refused, which Operations send
/// again under the same release id once the cause is corrected, then the ones waiting to be sent or retried.</summary>
public sealed class IndexModel(CatalogueApiClient api) : PageModel
{
    public IReadOnlyList<OrderReleaseListItem> Refused { get; private set; } = [];
    public IReadOnlyList<OrderReleaseListItem> Waiting { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public bool NothingToShow => Refused.Count == 0 && Waiting.Count == 0;

    public async Task<IActionResult> OnGetAsync()
    {
        var read = await api.ReadReleasesAsync(HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        Refused = [.. read.Value!.Where(release => release.Status == OrderReleaseContract.Rejected)];
        Waiting = [.. read.Value!.Where(release => release.Status != OrderReleaseContract.Rejected)];
        return Page();
    }

    public async Task<IActionResult> OnPostReplayAsync(Guid releaseId)
    {
        Message = await api.ReplayReleaseAsync(releaseId, HttpContext.RequestAborted) switch
        {
            ReleaseReplayStatus.Replayed => "The release will be sent again shortly, under the same release id.",
            ReleaseReplayStatus.NotRefused => "That release isn't refused any more, so it wasn't sent again.",
            ReleaseReplayStatus.Missing => "That release no longer exists.",
            _ => null
        };
        return Message is null ? StatusCode(StatusCodes.Status503ServiceUnavailable) : RedirectToPage();
    }

    /// <summary>A time as head office reads it: Dublin time.</summary>
    public static string Dublin(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, BusinessCalendar.TimeZone).ToString("ddd d MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
