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

    /// <summary>The form's town and type choices, being read together; a page starts them alongside its own reads.</summary>
    protected sealed record ChoiceReads(Task<DirectoryResult<TownChoice[]>> Towns, Task<DirectoryResult<DirectoryTypeChoice[]>> Types)
    {
        public Task Completion => Task.WhenAll(Towns, Types);
    }

    protected ChoiceReads ReadChoices() =>
        new(Directory.TownChoicesAsync(HttpContext.RequestAborted), Directory.LocationTypeChoicesAsync(HttpContext.RequestAborted));

    protected Task<IActionResult> FormAsync(TownChoice? existingTown = null, DirectoryTypeChoice? existingType = null) =>
        FormAsync(ReadChoices(), existingTown, existingType);

    /// <summary>Shows the form once both choice reads finish; a failed town read is reported before a failed type read.</summary>
    protected async Task<IActionResult> FormAsync(ChoiceReads choices, TownChoice? existingTown = null,
        DirectoryTypeChoice? existingType = null)
    {
        await choices.Completion;
        var towns = await choices.Towns;
        if (!towns.Success) return towns.FailureResult();
        Towns = Including(towns.Value!, existingTown, town => town.Id);
        var types = await choices.Types;
        if (!types.Success) return types.FailureResult();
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
