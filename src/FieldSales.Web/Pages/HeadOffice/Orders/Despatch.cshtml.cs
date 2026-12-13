using FieldSales.Ordering.Contracts;
using FieldSales.Web.Catalogue;
using FieldSales.Web.Presentation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.HeadOffice.Orders;

/// <summary>H-03 Despatch recording (WI-072, T-7.3.1): record what the warehouse actually sent against an Accepted order, as many
/// times as needed. Every line with something outstanding opens pre-filled at that quantity, with today's date, so "everything
/// shipped" is one action (H3.1); head office corrects the short lines. What each line has already had sent stacks in its own
/// column (H3.2).</summary>
public sealed class DespatchModel(CatalogueApiClient api) : PageModel
{
    public DespatchForm Form { get; private set; } = null!;

    [BindProperty] public DateOnly? DespatchedOn { get; set; }

    /// <summary>"Sending now" for each line with something outstanding, in the form's line order.</summary>
    [BindProperty] public List<LineInput> Lines { get; set; } = [];

    [TempData] public string? Message { get; set; }

    public bool CanRecord => Form.Status == OrderViewContract.Accepted && Form.Lines.Any(line => line.Outstanding > 0);

    /// <summary>Why nothing can be recorded, when that is so.</summary>
    public string? CannotRecord => Form.Status != OrderViewContract.Accepted
        ? "Only an accepted order can have a despatch recorded."
        : CanRecord ? null
        // An accepted order lists only the lines still to supply, so none means each was removed at acceptance (WI-080 D2).
        : Form.Lines.Count == 0 ? "Nothing is left to send: every line on this order was removed when it was accepted."
        : "Everything on this order has been sent.";

    public sealed class LineInput
    {
        public Guid LineId { get; set; }
        public decimal? Quantity { get; set; }
    }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        if (await LoadAsync(id) is { } failed) return failed;
        DespatchedOn = Form.Today;
        Lines = [.. Form.Lines.Where(line => line.Outstanding > 0).Select(line => new LineInput { LineId = line.LineId, Quantity = line.Outstanding })];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        DespatchRequest despatch = new(DespatchedOn,
            [.. Lines.Select(line => new DespatchRequestLine(line.LineId, line.Quantity ?? 0))]);
        OrderDecisionResult result = await api.RecordDespatchAsync(id, despatch, HttpContext.RequestAborted);
        switch (result.Status)
        {
            case OrderDecisionStatus.Made:
                Message = "Despatch recorded.";
                return RedirectToPage("Detail", new { id });
            case OrderDecisionStatus.NotAllowed:
                Message = "The order changed before the despatch could be recorded; this is it as it is now.";
                return RedirectToPage(new { id });
            case OrderDecisionStatus.Missing:
                return NotFound();
            case OrderDecisionStatus.Invalid:
                if (await LoadAsync(id) is { } failed) return failed;
                ModelState.AddErrors(result.Errors!, FieldFor);
                return Page();
            default:
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>The line's "Sending now" input, if it has one.</summary>
    public int? InputIndex(Guid lineId)
    {
        int index = Lines.FindIndex(line => line.LineId == lineId);
        return index < 0 ? null : index;
    }

    // The API keys a refusal by "despatchedOn", "lines" or the line's id.
    private string FieldFor(string field) =>
        field.Equals("despatchedOn", StringComparison.OrdinalIgnoreCase) ? nameof(DespatchedOn)
        : Guid.TryParse(field, out Guid lineId) && InputIndex(lineId) is int index ? $"{nameof(Lines)}[{index}].{nameof(LineInput.Quantity)}"
        : string.Empty;

    private async Task<IActionResult?> LoadAsync(Guid id)
    {
        var read = await api.ReadDespatchFormAsync(id, HttpContext.RequestAborted);
        if (!read.Found) return read.FailureResult();
        Form = read.Value!;
        return null;
    }
}
