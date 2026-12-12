using FieldSales.Web.Catalogue;
using FieldSales.Web.Presentation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Products;

/// <summary>H-14 (WI-076 D1): the product's availability panel, opened from the state on the record. One choice per state, each
/// state's extra field shown only when it is chosen. Retirement requires a separate review.</summary>
public sealed class AvailabilityModel(CatalogueApiClient catalogue) : PageModel
{
    public ProductDetails Details { get; private set; } = null!;
    public ProductAvailabilityItem Current { get; private set; } = null!;
    public RetirementPreview? Impact { get; private set; }
    [BindProperty] public ProductAvailabilityState State { get; set; }
    [BindProperty] public DateOnly? ExpectedBack { get; set; }
    // What the panel showed when it was opened (D8).
    [BindProperty] public ProductAvailabilityState? CurrentState { get; set; }
    [BindProperty] public DateOnly? CurrentExpectedBack { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        IActionResult result = await ShowAsync(id);
        if (result is not PageResult) return result;
        State = Current.State;
        ExpectedBack = Current.ExpectedBack;
        CurrentState = Current.State;
        CurrentExpectedBack = Current.ExpectedBack;
        return result;
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        // The date belongs to Temporarily unavailable: with any other choice it isn't sent.
        if (State != ProductAvailabilityState.TemporarilyUnavailable)
        {
            ExpectedBack = null;
            ModelState.Remove(nameof(ExpectedBack));
        }
        if (!ModelState.IsValid) return await ShowAsync(id);
        if (State == ProductAvailabilityState.Unavailable)
        {
            IActionResult page = await ShowAsync(id);
            if (page is not PageResult) return page;
            if (Current.State != CurrentState || Current.ExpectedBack != CurrentExpectedBack || Current.State == State)
                return RedirectToPage(new { id });
            var preview = await catalogue.RetirementImpactAsync(id, HttpContext.RequestAborted);
            if (!preview.Found) return preview.FailureResult();
            Impact = preview.Value;
            return page;
        }
        SaveAvailabilityResult result = await catalogue.SetProductAvailabilityAsync(id,
            new(State, ExpectedBack, CurrentState, CurrentExpectedBack), HttpContext.RequestAborted);
        return await FinishAsync(id, result);
    }

    public async Task<IActionResult> OnPostRetireAsync(Guid id, string previewProof, bool confirmed)
    {
        SaveAvailabilityResult result = await catalogue.ConfirmRetirementAsync(id,
            new(previewProof, confirmed), HttpContext.RequestAborted);
        ModelState.Clear();
        return await FinishAsync(id, result, reload: true);
    }

    private async Task<IActionResult> FinishAsync(Guid id, SaveAvailabilityResult result, bool reload = false)
    {
        if (result.Status == SaveAvailabilityStatus.Saved) return RedirectToPage("Detail", new { id });
        if (result.Status == SaveAvailabilityStatus.Missing) return NotFound();
        if (result.Status != SaveAvailabilityStatus.Invalid || result.Errors is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        ModelState.AddErrors(result.Errors);
        return reload ? await OnGetAsync(id) : await ShowAsync(id);
    }

    private async Task<IActionResult> ShowAsync(Guid id)
    {
        var read = await catalogue.ProductDetailsAsync(id, HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        Details = read.Value!;
        Current = Details.Availability ?? new(ProductAvailabilityState.Active, null, true, ProductAvailabilityText.Active);
        return Page();
    }
}
