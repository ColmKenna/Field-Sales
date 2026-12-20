using FieldSales.Directory.Contracts;
using FieldSales.Web.Directory;
using Microsoft.AspNetCore.Mvc;

namespace FieldSales.Web.Pages.HeadOffice.Locations;

public sealed class DetailModel(DirectoryApiClient directory) : LocationFormPageModel(directory)
{
    [BindProperty] public string? Version { get; set; }
    public LocationDetails Location { get; private set; } = null!;
    [BindProperty(SupportsGet = true)] public bool ShowInactive { get; set; }
    public LocationContactsPage Contacts { get; private set; } = null!;
    public Task<IActionResult> OnGetAsync(Guid id) => ShowAsync(id, fillForm: true);
    public Task<IActionResult> OnPostAsync(Guid id) => SaveAsync(id, false);
    public Task<IActionResult> OnPostConfirmAsync(Guid id) => SaveAsync(id, true);
    private async Task<IActionResult> SaveAsync(Guid id, bool confirmed)
    {
        if (ModelState.IsValid)
        {
            var result = await Directory.EditLocationAsync(id, new(Name, TownId, Eircode, Version, confirmed, LocationTypeId), HttpContext.RequestAborted);
            if (result.Success) return RedirectToPage(new { id });
            var failure = AddSaveError(result);
            if (failure is not null) return failure;
        }
        // After a refused edit the form keeps what the user typed.
        return await ShowAsync(id, fillForm: false);
    }
    /// <summary>The location, its contacts and the form's choices don't depend on each other, so they are read at the same
    /// time. A failure is still reported in that order.</summary>
    private async Task<IActionResult> ShowAsync(Guid id, bool fillForm)
    {
        var location = Directory.LocationAsync(id, HttpContext.RequestAborted);
        var contacts = Directory.LocationContactsAsync(id, ShowInactive, HttpContext.RequestAborted);
        ChoiceReads choices = ReadChoices();
        await Task.WhenAll(location, contacts, choices.Completion);
        var read = await location;
        if (!read.Success) return read.FailureResult();
        Location = read.Value!;
        if (fillForm)
        {
            Name = Location.Name; TownId = Location.Town.Id; Eircode = Location.Eircode; Version = Location.Version;
            LocationTypeId = Location.Type?.Id;
        }
        var roster = await contacts;
        if (!roster.Success) return roster.FailureResult();
        Contacts = roster.Value!;
        return await FormAsync(choices, Location.Town, Location.Type);
    }
}
