using FieldSales.Web.Directory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Presentation;

public static class RefusalExtensions
{
    /// <summary>Shows a refused change (400 or 409) on the form under <paramref name="field"/> and returns null, so the page
    /// re-renders. Any other failure is returned as its status.</summary>
    public static IActionResult? ShowRefusal<T>(this PageModel page, DirectoryResult<T> result, string field,
        string message = "This change could not be saved.")
    {
        if (!result.IsRefusal) return page.StatusCode((int)result.Status);
        page.ModelState.AddModelError(field, result.Error ?? message);
        return null;
    }
}
