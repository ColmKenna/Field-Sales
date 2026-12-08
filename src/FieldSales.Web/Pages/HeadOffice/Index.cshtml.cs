using FieldSales.Pricing;
using FieldSales.Web.Catalogue;
using FieldSales.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice;

/// <summary>H-01 Worklist (WI-069): the things that need a person. Orders never do (H1.6), so until range proposals and
/// duplicate matches arrive (E22, E23) it reads "Nothing needs a decision.", with a quiet link to the order list (H1.8). Below
/// the items it counts the orders on hold, opening H-06, so a held order is seen daily (H2.9, WI-071).</summary>
public sealed class IndexModel(StaffAreaService areas, CatalogueApiClient api, TimeProvider clock) : PageModel
{
    public DateOnly Today { get; private set; }

    /// <summary>The orders on hold now; empty when they couldn't be counted.</summary>
    public int? Held { get; private set; }

    /// <summary>"2 orders on hold", or that they couldn't be checked; empty when none are held.</summary>
    public string? HeldLine => Held switch
    {
        null => "Couldn't check orders on hold",
        0 => null,
        1 => "1 order on hold",
        int count => $"{count} orders on hold"
    };

    public async Task<IActionResult> OnGetAsync()
    {
        await areas.RememberAreaAsync(User, StaffAreas.HeadOffice, HttpContext.RequestAborted);
        Today = BusinessCalendar.Today(clock.GetUtcNow());
        // The Worklist still opens when the count can't be read, saying so rather than hiding held orders.
        var held = await api.ReadHeldOrdersAsync(1, HttpContext.RequestAborted);
        Held = held.Found ? held.Value!.Total : null;
        return Page();
    }
}
