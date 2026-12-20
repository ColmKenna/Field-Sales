using FieldSales.Directory.Contracts;
using FieldSales.Web.Coverage;
using FieldSales.StaffAccess;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Pages.Coverage;

public sealed class LocationChangeModel(CoverageApiClient coverage, IDataProtectionProvider protection) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? EntryProof { get; set; }
    [BindProperty] public string? RepSubject { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public string? PreviewProof { get; set; }
    [BindProperty] public bool Confirmed { get; set; }
    public LocationCoverageActions Actions { get; private set; } = null!;
    public LocationChangeContext Entry { get; private set; } = null!;
    public IReadOnlyList<StaffChoice> Reps { get; private set; } = [];
    public AssignmentImpactDetails? Preview { get; private set; }
    public string? Notice { get; private set; }
    public string ReturnPage => Entry.FromUnassigned ? "./Unassigned" : "./Location";
    public Guid? ReturnLocationId => Entry.FromUnassigned ? null : Entry.LocationId;
    public string Heading => Entry.Intent == "Town" ? "Assign " + Actions.Location.TownName + " (Town)"
        : Entry.Intent == "Source" ? "Transfer " + Actions.Location.Owner!.SourceName + " (" + Entry.Source!.Level + ")"
        : (Actions.Location.Owner is null ? "Assign" : "Change") + " just this shop";

    public async Task<IActionResult> OnGetAsync(Guid id) => await LoadAsync(id) ?? Page();
    public async Task<IActionResult> OnPostPreviewAsync(Guid id)
    {
        if (await LoadAsync(id) is { } denied) return denied;
        if (!ValidRecipient()) return Page();
        if (Entry.IsTransfer)
            return RedirectToPage("./Transfer", new { repSubject = Entry.OwnerSubject, receivingRepSubject = RepSubject,
                pull = true, pullAssignmentId = Entry.SourceAssignmentId, reason = Reason, locationEntry = EntryProof });
        var result = await coverage.PreviewAddAsync(Command(), HttpContext.RequestAborted);
        if (result.Success) SetPreview(result.Value!);
        else if (result.IsRefusal)
            ModelState.AddModelError("", result.Error ?? "Coverage changed. Return to the Location and review it again.");
        else return result.FailureResult();
        return Page();
    }
    public async Task<IActionResult> OnPostSaveAsync(Guid id)
    {
        if (await LoadAsync(id, true) is { } denied) return denied;
        if (Entry.IsTransfer) return BadRequest("Review this assignment through Transfer.");
        if (!ValidRecipient()) return Page();
        var result = await coverage.SaveAddAsync(Command(), HttpContext.RequestAborted);
        if (result.Success && result.Value?.Saved == true)
        {
            if (Entry.FromUnassigned)
            {
                string rep = Reps.Single(row => row.Subject == RepSubject).Name;
                TempData["AssignmentNotice"] = Entry.Intent == "Town"
                    ? $"{Actions.Location.TownName}: {rep} (via {Actions.Location.TownName})."
                    : $"{Actions.Location.Name}: {rep} (assigned directly).";
                return RedirectToPage("./Unassigned");
            }
            TempData["AssignmentNotice"] = "Assignment change saved.";
            return RedirectToPage("./Location", new { id });
        }
        if (result.Value?.Preview is { } fresh) { SetPreview(fresh); Notice = "Nothing was saved. " + result.Error; }
        else if (result.IsRefusal)
            ModelState.AddModelError("", result.Error ?? "Nothing was saved. Review this change again.");
        else return result.FailureResult();
        return Page();
    }
    private AddTerritoryAssignmentRequest Command() => new(RepSubject, Entry.Target, Reason, PreviewProof, Confirmed);
    private void SetPreview(AssignmentImpactDetails preview)
    {
        Preview = preview; PreviewProof = preview.Proof; Confirmed = false;
        ModelState.Remove(nameof(PreviewProof)); ModelState.Remove(nameof(Confirmed));
    }
    private bool ValidRecipient()
    {
        if (!Reps.Any(rep => rep.Subject == RepSubject)) ModelState.AddModelError(nameof(RepSubject), "Choose an eligible rep whose assignments you can manage.");
        return ModelState.IsValid;
    }
    private async Task<IActionResult?> LoadAsync(Guid id, bool saving = false)
    {
        var entry = LocationChangeContext.Read(protection, User, EntryProof);
        if (entry is null || entry.LocationId != id) return BadRequest("Return to the Location and choose a coverage action.");
        // Every read here depends only on the entry proof and the user's roles, so they run at the same time. Each failure is
        // still reported in the order below.
        CancellationToken ct = HttpContext.RequestAborted;
        var actions = coverage.LocationActionsAsync(id, ct);
        var transferReview = entry.IsTransfer ? coverage.TransferReviewAsync(entry.OwnerSubject!, ct) : null;
        var assignmentOptions = entry.IsTransfer ? null : coverage.OptionsAsync(null, ct);
        var reportingLines = !entry.IsTransfer && User.IsInRole(BusinessRoles.HeadOfficeUser) ? coverage.ReportingLinesAsync(ct) : null;
        await Task.WhenAll(new Task?[] { actions, transferReview, assignmentOptions, reportingLines }.OfType<Task>());
        var result = await actions;
        if (!result.Success) return result.FailureResult();
        Actions = result.Value!; Entry = entry;
        if (!entry.Matches(Actions, saving)) return StatusCode(409, "Coverage changed. Return to the Location and review it again.");
        if (transferReview is not null)
        {
            var review = await transferReview;
            if (!review.Success) return review.FailureResult();
            if (!review.Value!.Assignments.Any(row => row.Selection.AssignmentId == entry.SourceAssignmentId && row.Selection.Target == entry.Target))
                return StatusCode(409, "The source assignment changed. Return to the Location.");
            Reps = review.Value.ReceivingReps;
        }
        else
        {
            var options = await assignmentOptions!;
            if (!options.Success) return options.FailureResult();
            if (!options.Value!.Targets.Any(row => row.Target == entry.Target)) return StatusCode(409, "This assignment target is no longer available.");
            Reps = options.Value.Reps.Where(rep => rep.Subject != Actions.Location.Owner?.Rep.Subject).ToArray();
            // The stored assignment's RepSubject references RepReportingLines.
            // General Add previews can include an unconfigured HO recipient;
            // this focused chooser offers only changes the existing schema can save.
            if (reportingLines is not null)
            {
                var reporting = await reportingLines;
                if (!reporting.Success) return reporting.FailureResult();
                var configured = reporting.Value!.Lines.Select(row => row.Line.RepSubject).ToHashSet(StringComparer.Ordinal);
                Reps = Reps.Where(rep => configured.Contains(rep.Subject)).ToArray();
            }
        }
        return null;
    }
}
