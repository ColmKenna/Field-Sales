using FieldSales.Directory.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace FieldSales.Web.Directory;

public abstract class LocationFormPageModel(DirectoryApiClient directory) : DirectoryFormPageModel(directory)
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public Guid? TownId { get; set; }
    [BindProperty] public string? Eircode { get; set; }
    [BindProperty] public Guid? LocationTypeId { get; set; }
    public IReadOnlyList<TownChoice> Towns { get; private set; } = [];
    public IReadOnlyList<DirectoryTypeChoice> Types { get; private set; } = [];
    public bool DuplicateWarning { get; private set; }

    protected async Task<IActionResult> FormAsync(TownChoice? existingTown = null, DirectoryTypeChoice? existingType = null)
    {
        var towns = await Directory.TownChoicesAsync(HttpContext.RequestAborted);
        if (!towns.Success) return StatusCode((int)towns.Status);
        Towns = Including(towns.Value!, existingTown, town => town.Id);
        var types = await Directory.LocationTypeChoicesAsync(HttpContext.RequestAborted);
        if (!types.Success) return StatusCode((int)types.Status);
        Types = Including(types.Value!, existingType, type => type.Id);
        return Page();
    }

    /// <summary>A refused location may be a likely duplicate, which the form asks the user to confirm.</summary>
    protected override IActionResult? AddSaveError<T>(DirectoryResult<T> result, Func<string?, string?>? fieldMap = null)
    {
        DuplicateWarning = result.RequiresDuplicateConfirmation;
        return base.AddSaveError(result, fieldMap);
    }
}
