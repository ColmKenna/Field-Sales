using FieldSales.Ordering.Contracts;
using FieldSales.Web.Catalogue;
using FieldSales.Web.Presentation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Orders;

/// <summary>H-02 Order detail (WI-069, T-7.1.2): a record of what was captured and what happened to it (H2.6): who captured the
/// order and when, its notes as sentences (H2.7), its lines as captured and both totals labelled (H2.3). Before the cut-off it
/// offers head office's hand decisions (WI-070, H2.9): Hold and Reject while Pending, Release and Reject while Held; none once
/// the order is accepted or rejected. An Accepted order's lines show what the warehouse has sent and what is outstanding, with a
/// link to record a despatch while anything is (WI-072, T-7.3.1). A line removed at acceptance reads "Not supplied" with its
/// reason in place of its price and amount (WI-080, T-8.4.1). Nothing on it edits an order's lines.</summary>
public sealed class DetailModel(CatalogueApiClient api) : PageModel
{
    public OrderRecord Order { get; private set; } = null!;

    /// <summary>The hold note, required and internal to head office.</summary>
    [BindProperty] public string? Note { get; set; }

    /// <summary>The rejection reason, which the rep and customer see.</summary>
    [BindProperty] public string? Reason { get; set; }

    [TempData] public string? Message { get; set; }

    /// <summary>The decision form to show open: one that was refused for its text.</summary>
    public string? OpenDecision { get; private set; }

    public bool IsPending => Order.Status == OrderViewContract.Pending;

    public bool Allows(string decision) => Order.Actions?.Contains(decision) == true;

    /// <summary>True once the order's lines carry what has been sent against them.</summary>
    public bool ShowsDespatch => Order.Lines.Any(line => line.Outstanding is not null);

    public async Task<IActionResult> OnGetAsync(Guid id) => await LoadAsync(id) ?? Page();

    public Task<IActionResult> OnPostHoldAsync(Guid id) =>
        DecideAsync(id, OrderViewContract.Hold, api.HoldOrderAsync(id, Note, HttpContext.RequestAborted), "The order is on hold.");

    public Task<IActionResult> OnPostRejectAsync(Guid id) =>
        DecideAsync(id, OrderViewContract.Reject, api.RejectOrderAsync(id, Reason, HttpContext.RequestAborted), "The order is rejected.");

    public Task<IActionResult> OnPostReleaseAsync(Guid id) =>
        DecideAsync(id, OrderViewContract.Release, api.ReleaseOrderAsync(id, HttpContext.RequestAborted),
            "The order is released: it is accepted and will be sent to the warehouse shortly.");

    private async Task<IActionResult> DecideAsync(Guid id, string decision, Task<OrderDecisionResult> deciding, string made)
    {
        OrderDecisionResult result = await deciding;
        switch (result.Status)
        {
            case OrderDecisionStatus.Made:
                Message = made;
                return RedirectToPage(new { id });
            case OrderDecisionStatus.NotAllowed:
                Message = "The order changed before that could be done; it may have reached its cut-off. This is where it is now.";
                return RedirectToPage(new { id });
            case OrderDecisionStatus.Missing:
                return NotFound();
            case OrderDecisionStatus.Invalid:
                ModelState.AddErrors(result.Errors!, field => field.Equals("note", StringComparison.OrdinalIgnoreCase) ? nameof(Note)
                    : field.Equals("reason", StringComparison.OrdinalIgnoreCase) ? nameof(Reason) : string.Empty);
                OpenDecision = decision;
                return await LoadAsync(id) ?? Page();
            default:
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task<IActionResult?> LoadAsync(Guid id)
    {
        var read = await api.ReadOrderAsync(id, HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        Order = read.Value!;
        return null;
    }

    /// <summary>"Captured by Colm · taken Mon 21 Sep · received 21 Sep 16:42 · accepted automatically 17:10", or "accepted when
    /// released" for an order head office released from a hold.</summary>
    public string Provenance
    {
        get
        {
            string text = $"Captured by {Order.CapturedBy} · taken {OrderDisplay.Day(Order.TakenOn)} · received {OrderDisplay.DayAndTime(Order.ReceivedUtc)}";
            if (Order.AcceptedUtc is not DateTimeOffset accepted) return text;
            return Order.Hold is null
                ? $"{text} · accepted automatically {OrderDisplay.DayAndTime(accepted)}"
                : $"{text} · accepted when released {OrderDisplay.DayAndTime(accepted)}";
        }
    }

    /// <summary>Where the order is now: "Pending - accepted at 4pm unless held", "On hold since 1 Oct 14:00 by Orla Byrne" or
    /// "Rejected — Account on hold"; for an Accepted order, how much of it has gone (T-7.3.1).</summary>
    public string? StatusNote => Order.Status switch
    {
        OrderViewContract.Pending => Order.DueUtc is DateTimeOffset due
            ? $"Pending - accepted at {OrderDisplay.Hour(TimeOnly.FromDateTime(OrderDisplay.Dublin(due)))} unless held"
            : "Pending - accepted at the next cut-off unless held",
        OrderViewContract.Held when Order.Hold is { } hold => $"On hold since {OrderDisplay.DayAndTime(hold.AtUtc)} by {hold.By}",
        OrderViewContract.Accepted when Order.Fulfilment is not null => OrderDisplay.Fulfilment(Order.Fulfilment),
        OrderViewContract.Rejected when Order.Rejection is { } rejection =>
            $"Rejected — {rejection.Text} ({rejection.By}, {OrderDisplay.DayAndTime(rejection.AtUtc)})",
        _ => null
    };

    public string TotalAccepted => Order.TotalAccepted is decimal accepted ? OrderDisplay.Money(accepted)
        : Order.Status == OrderViewContract.Rejected ? "— rejected" : "— not accepted yet";
}