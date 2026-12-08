using FieldSales.Ordering.Contracts;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Orders;

/// <summary>H-02 Order detail (WI-069, T-7.1.2): a record, not a decision (H2.6). It shows who captured the order and when,
/// what happened to it, its notes as sentences (H2.7), its lines as captured and both totals labelled (H2.3). Nothing on it
/// accepts, releases or edits an order.</summary>
public sealed class DetailModel(CatalogueApiClient api) : PageModel
{
    public OrderRecord Order { get; private set; } = null!;

    public bool IsPending => Order.Status == OrderViewContract.Pending;

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var read = await api.ReadOrderAsync(id, HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        Order = read.Value!;
        return Page();
    }

    /// <summary>"Captured by Colm · taken Mon 21 Sep · received 21 Sep 16:42 · accepted automatically 17:10".</summary>
    public string Provenance
    {
        get
        {
            string text = $"Captured by {Order.CapturedBy} · taken {OrderDisplay.Day(Order.TakenOn)} · received {OrderDisplay.DayAndTime(Order.ReceivedUtc)}";
            return Order.AcceptedUtc is DateTimeOffset accepted ? $"{text} · accepted automatically {OrderDisplay.DayAndTime(accepted)}" : text;
        }
    }

    /// <summary>"Pending - accepted at 4pm" while the order waits for its cut-off.</summary>
    public string? PendingNote => !IsPending ? null
        : Order.DueUtc is DateTimeOffset due ? $"Pending - accepted at {OrderDisplay.Hour(TimeOnly.FromDateTime(OrderDisplay.Dublin(due)))}"
        : "Pending - accepted at the next cut-off";
}