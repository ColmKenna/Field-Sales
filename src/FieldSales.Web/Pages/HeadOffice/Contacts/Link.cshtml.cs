using FieldSales.Directory.Contracts;
using FieldSales.Web.Directory;
using FieldSales.Web.Presentation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Contacts;

public sealed class LinkModel(DirectoryApiClient directory) : PageModel
{
    [BindProperty(SupportsGet = true)] public Guid? LocationId { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? ContactId { get; set; }
    [BindProperty] public string? LocationVersion { get; set; }
    public IReadOnlyList<ContactChoice> Contacts { get; private set; } = [];
    public IReadOnlyList<ContactLocationChoice> Locations { get; private set; } = [];
    public async Task<IActionResult> OnGetAsync()
    {
        var roster = LocationId is Guid id ? directory.LocationContactsAsync(id, false, HttpContext.RequestAborted) : null;
        ChoiceReads choices = ReadChoices();
        await Task.WhenAll(choices.Completion, (Task?)roster ?? Task.CompletedTask);
        if (roster is not null)
        {
            var read = await roster;
            if (!read.Success) return read.FailureResult();
            LocationVersion = read.Value!.LocationVersion;
        }
        return await LoadAsync(choices);
    }
    // Selecting a shop first is a read-only GET, so the version belongs to that shop.
    public async Task<IActionResult> OnPostAsync()
    {
        if (ModelState.IsValid && LocationId is Guid location && ContactId is Guid contact)
        {
            var result = await directory.LinkContactAsync(location, new(contact, LocationVersion), HttpContext.RequestAborted);
            if (result.Success)
            {
                TempData["ContactNotice"] = result.Value!.AlreadyLinked ? "This contact is already linked."
                    : result.Value.AutomaticallyMadeMain ? "First active contact made Main automatically." : "Contact linked.";
                return RedirectToPage("/HeadOffice/Locations/Detail", new { id = location });
            }
            if (this.ShowRefusal(result, result.Field ?? string.Empty, "This link could not be saved.") is { } failure) return failure;
        }
        else ModelState.AddModelError(string.Empty, "Choose a contact and location.");
        ChoiceReads choices = ReadChoices();
        await choices.Completion;
        return await LoadAsync(choices);
    }
    /// <summary>The contact and location choices, read at the same time as each other and as the selected shop's roster.</summary>
    private sealed record ChoiceReads(Task<DirectoryResult<ContactChoice[]>> Contacts, Task<DirectoryResult<ContactLocationChoice[]>> Locations)
    {
        public Task Completion => Task.WhenAll(Contacts, Locations);
    }
    private ChoiceReads ReadChoices() => new(directory.ContactChoicesAsync(HttpContext.RequestAborted),
        directory.ContactLocationChoicesAsync(HttpContext.RequestAborted));
    /// <summary>Shows the page from finished choice reads; a failed contact read is reported before a failed location read.</summary>
    private async Task<IActionResult> LoadAsync(ChoiceReads choices)
    {
        var contacts = await choices.Contacts;
        if (!contacts.Success) return contacts.FailureResult();
        Contacts = contacts.Value!;
        var locations = await choices.Locations;
        if (!locations.Success) return locations.FailureResult();
        Locations = locations.Value!;
        return Page();
    }
}
