using System.Globalization;
using FieldSales.Ordering.Contracts;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Orders;

/// <summary>H-31 Order list (WI-069, T-7.1.2): head office looks at orders when it wants to. It opens on today's Pending
/// orders (H31.1), filters by status, date, Location and rep with a search (H31.2), and counts the day in a footer with no
/// actions (H31.3). Each row opens the order's record.</summary>
public sealed class IndexModel(CatalogueApiClient api) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Date { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? Location { get; set; }
    [BindProperty(SupportsGet = true)] public string? Rep { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    /// <summary>The page of results, as <c>p</c>: "page" is reserved by Razor Pages.</summary>
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNumber { get; set; } = 1;

    public OrderListPage List { get; private set; } = null!;
    public bool HasPrevious => List.Page > 1;
    public bool HasNext => (long)List.Page * OrderViewContract.PageSize < List.Matching;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!ModelState.IsValid) return BadRequest();
        var read = await api.ReadOrdersAsync(Date, Status, Location, Rep, Q, Math.Max(PageNumber, 1), HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        List = read.Value!;
        return Page();
    }

    /// <summary>The footer: "58 orders today · 41 Pending until 4pm · 2 Held", the Held count once there are any.</summary>
    public string Footer
    {
        get
        {
            string day = List.Date == List.Today ? "today" : "on " + OrderDisplay.Day(List.Date);
            string orders = $"{List.DayOrders} {(List.DayOrders == 1 ? "order" : "orders")} {day}";
            string pending = List.CutOff is TimeOnly cutOff
                ? $"{List.DayPending} Pending until {OrderDisplay.Hour(cutOff)}"
                : $"{List.DayPending} Pending";
            return List.DayHeld > 0 ? $"{orders} · {pending} · {List.DayHeld} Held" : $"{orders} · {pending}";
        }
    }

    /// <summary>The query string for another page of the same filtered list.</summary>
    public Dictionary<string, string> RouteFor(int page) => new()
    {
        ["status"] = List.Status,
        ["date"] = List.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["location"] = Location?.ToString() ?? "",
        ["rep"] = Rep ?? "",
        ["q"] = Q ?? "",
        ["p"] = page.ToString(CultureInfo.InvariantCulture)
    };
}