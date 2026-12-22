using FieldSales.Directory.Contracts;
using FieldSales.Web.Directory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Customers;

public sealed class IndexModel(DirectoryApiClient directory) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    /// <summary>The page of results, as <c>p</c>: "page" is reserved by Razor Pages.</summary>
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNumber { get; set; } = 1;
    public CustomerSearchResponse Results { get; private set; } = new([]);
    public IReadOnlyList<CustomerSummary> Customers => Results.Items;
    public bool HasPrevious => Results.Page > 1;
    public bool HasNext => (long)Results.Page * Results.PageSize < Results.TotalCount;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!ModelState.IsValid) return BadRequest();
        Query = Query?.Trim() ?? string.Empty;
        var result = await directory.SearchCustomersAsync(Query, page: Math.Max(PageNumber, 1), ct: HttpContext.RequestAborted);
        if (!result.Success) return result.FailureResult();
        Results = result.Value!;
        return Page();
    }

    /// <summary>The query string for another page of the same filtered list.</summary>
    public Dictionary<string, string> RouteFor(int page)
    {
        Dictionary<string, string> route = new() { ["p"] = page.ToString() };
        if (!string.IsNullOrEmpty(Query)) route["Query"] = Query;
        return route;
    }
}
