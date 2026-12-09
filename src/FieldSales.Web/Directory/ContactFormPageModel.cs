using FieldSales.Directory.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace FieldSales.Web.Directory;

public abstract class ContactFormPageModel(DirectoryApiClient directory) : DirectoryFormPageModel(directory)
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public Guid? ContactTypeId { get; set; }
    [BindProperty] public string? Phone { get; set; }
    [BindProperty] public string? Email { get; set; }
    public IReadOnlyList<DirectoryTypeChoice> Types { get; private set; } = [];

    protected async Task<IActionResult> FormAsync(DirectoryTypeChoice? existingType = null)
    {
        var result = await Directory.ContactTypeChoicesAsync(HttpContext.RequestAborted);
        if (!result.Success) return StatusCode((int)result.Status);
        Types = Including(result.Value!, existingType, type => type.Id);
        return Page();
    }
}
