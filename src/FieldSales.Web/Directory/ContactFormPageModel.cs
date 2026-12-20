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

    /// <summary>Starts reading the form's type choices, so a page can read them alongside its own record.</summary>
    protected Task<DirectoryResult<DirectoryTypeChoice[]>> ReadTypeChoicesAsync() =>
        Directory.ContactTypeChoicesAsync(HttpContext.RequestAborted);

    protected Task<IActionResult> FormAsync(DirectoryTypeChoice? existingType = null) => FormAsync(ReadTypeChoicesAsync(), existingType);

    protected async Task<IActionResult> FormAsync(Task<DirectoryResult<DirectoryTypeChoice[]>> choices, DirectoryTypeChoice? existingType = null)
    {
        var result = await choices;
        if (!result.Success) return result.FailureResult();
        Types = Including(result.Value!, existingType, type => type.Id);
        return Page();
    }
}
