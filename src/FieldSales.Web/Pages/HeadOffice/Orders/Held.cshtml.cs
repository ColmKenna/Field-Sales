using FieldSales.Ordering.Contracts;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Orders;

/// <summary>H-06 Held orders (WI-071, T-7.2.2): makes sure nothing parked is forgotten. Every held order, oldest hold first,
/// with its internal note and how long it has been held; each row releases it (accepted at once, H2.9) or rejects it with a
/// reason, through the decisions H-02 makes (T-7.2.1).</summary>
public sealed class HeldModel(CatalogueApiClient api) : PageModel
{
    /// <summary>The page of results, as <c>p</c>: "page" is reserved by Razor Pages.</summary>
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNumber { get; set; } = 1;

    /// <summary>The rejection reason, which the rep and customer see.</summary>
    [BindProperty] public string? Reason { get; set; }

    [TempData] public string? Message { get; set; }

    public HeldOrderList List { get; private set; } = null!;

    /// <summary>The order whose Reject form is open again because its reason was refused, with why.</summary>
    public Guid? OpenReject { get; private set; }
    public string? ReasonError { get; private set; }

    public bool HasPrevious => List.Page > 1;
    public bool HasNext => (long)List.Page * OrderViewContract.PageSize < List.Total;

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ?? Page();

    public async Task<IActionResult> OnPostReleaseAsync(Guid id) =>
        Decided(await api.ReleaseOrderAsync(id, HttpContext.RequestAborted),
            "Released: the order is accepted and will be sent to the warehouse shortly.") ?? await RefusedAsync(id);

    public async Task<IActionResult> OnPostRejectAsync(Guid id)
    {
        OrderDecisionResult result = await api.RejectOrderAsync(id, Reason, HttpContext.RequestAborted);
        if (Decided(result, "Rejected: the rep and customer will see the reason.") is { } done) return done;
        OpenReject = id;
        ReasonError = string.Join(" ", result.Errors!.SelectMany(pair => pair.Value));
        return await RefusedAsync(id);
    }

    /// <summary>"2d 3h" since the order was held, by the API's clock.</summary>
    public string HeldFor(HeldOrderItem order) => OrderDisplay.HeldFor(List.NowUtc - order.HeldUtc);

    private IActionResult? Decided(OrderDecisionResult result, string made)
    {
        switch (result.Status)
        {
            case OrderDecisionStatus.Made:
                Message = made;
                return RedirectToPage();
            case OrderDecisionStatus.NotAllowed or OrderDecisionStatus.Missing:
                Message = "That order changed before it could be done; this is the list as it is now.";
                return RedirectToPage();
            case OrderDecisionStatus.Invalid:
                return null;
            default:
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task<IActionResult> RefusedAsync(Guid id) => await LoadAsync() ?? Page();

    private async Task<IActionResult?> LoadAsync()
    {
        var read = await api.ReadHeldOrdersAsync(Math.Max(PageNumber, 1), HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        List = read.Value!;
        return null;
    }
}
