using FieldSales.Directory.Contracts;
using FieldSales.Web.Directory;
using Microsoft.AspNetCore.Mvc;

namespace FieldSales.Web.Pages.HeadOffice.Locations;

public sealed class CreateModel(DirectoryApiClient directory) : LocationFormPageModel(directory)
{
    public CustomerDetails Customer { get; private set; } = null!;
    public Task<IActionResult> OnGetAsync(Guid customerId) => ShowAsync(customerId);
    public Task<IActionResult> OnPostAsync(Guid customerId) => SaveAsync(customerId, false);
    public Task<IActionResult> OnPostConfirmAsync(Guid customerId) => SaveAsync(customerId, true);
    private async Task<IActionResult> SaveAsync(Guid customerId, bool confirmed)
    {
        if (!ModelState.IsValid) return await ShowAsync(customerId);
        var result = await Directory.AddLocationAsync(customerId, new(Name, TownId, Eircode, confirmed, LocationTypeId), HttpContext.RequestAborted);
        if (result.Success) return RedirectToPage("Detail", new { id = result.Value!.Id });
        return AddSaveError(result) ?? await ShowAsync(customerId);
    }
    /// <summary>The customer and the form's choices are read at the same time; a failed customer read is reported first.</summary>
    private async Task<IActionResult> ShowAsync(Guid customerId)
    {
        var customer = Directory.CustomerAsync(customerId, HttpContext.RequestAborted);
        ChoiceReads choices = ReadChoices();
        await Task.WhenAll(customer, choices.Completion);
        var result = await customer;
        if (!result.Success) return result.FailureResult();
        Customer = result.Value!;
        return await FormAsync(choices);
    }
}
