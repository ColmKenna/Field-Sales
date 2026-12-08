using FieldSales.Pricing;
using FieldSales.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice;

/// <summary>H-01 Worklist (WI-069): the things that need a person. Orders never do (H1.6), so until range proposals and
/// duplicate matches arrive (E22, E23) it reads "Nothing needs a decision.", with a quiet link to the order list (H1.8).</summary>
public sealed class IndexModel(StaffAreaService areas, TimeProvider clock) : PageModel
{
    public DateOnly Today { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        await areas.RememberAreaAsync(User, StaffAreas.HeadOffice, HttpContext.RequestAborted);
        Today = BusinessCalendar.Today(clock.GetUtcNow());
        return Page();
    }
}