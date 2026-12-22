using System.Globalization;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Products;

public sealed class IndexModel(CatalogueApiClient catalogue) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? CategoryId { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? BrandId { get; set; }
    /// <summary>The page of results, as <c>p</c>: "page" is reserved by Razor Pages.</summary>
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNumber { get; set; } = 1;
    public ProductSearchResponse Results { get; private set; } = new([], [], []);
    public bool HasPrevious => Results.Page > 1;
    public bool HasNext => (long)Results.Page * Results.PageSize < Results.TotalCount;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!ModelState.IsValid) return BadRequest();
        Query = Query?.Trim() ?? string.Empty;
        var read = await catalogue.SearchProductsAsync(Query, CategoryId, BrandId,
            page: Math.Max(PageNumber, 1), cancellationToken: HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        Results = read.Value!;
        return Page();
    }

    /// <summary>The query string for another page of the same filtered list.</summary>
    public Dictionary<string, string> RouteFor(int page)
    {
        Dictionary<string, string> route = new() { ["p"] = page.ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrEmpty(Query)) route["Query"] = Query;
        if (CategoryId is Guid category) route["CategoryId"] = category.ToString();
        if (BrandId is Guid brand) route["BrandId"] = brand.ToString();
        return route;
    }
}
