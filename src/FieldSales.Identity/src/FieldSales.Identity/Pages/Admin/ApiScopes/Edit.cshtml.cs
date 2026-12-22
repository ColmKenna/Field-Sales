using FieldSales.Identity.Pages.Shared;
using FieldSales.Identity.Services.ApiScopes;
using FieldSales.Identity.Services.Scopes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Identity.Pages.Admin.ApiScopes;

public sealed class EditModel(IApiScopeEditorService apiScopeEditorService) : PageModel
{
    private readonly IApiScopeEditorService apiScopeEditorService = apiScopeEditorService;

    // Bound from the query string only (never form body) so a tampered hidden/posted
    // field can never redirect a save/claim edit onto a different scope's row.
    [FromQuery] public string Name { get; set; } = string.Empty;

    [BindProperty] public ScopeBasicsInputModel Input { get; set; } = new();

    public string? ClaimType { get; set; }

    public ApiScopeEditorModel Editor { get; private set; } = new()
    {
        Name = string.Empty,
        DisplayName = null,
        Description = null,
        Claims = []
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            return NotFound();

        ApiScopeEditorModel? editor =
            await apiScopeEditorService.GetForEditAsync(ScopeName.Create(Name), cancellationToken);
        if (editor is null)
            return NotFound();

        Editor = editor;
        Input = ScopeBasicsInputModel.FromValues(
            editor.DisplayName,
            editor.Description,
            editor.Enabled,
            editor.Required,
            editor.Emphasize,
            editor.ShowInDiscoveryDocument);

        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            return NotFound();

        if (!ModelState.IsValid)
        {
            ApiScopeEditorModel? editor =
                await apiScopeEditorService.GetForEditAsync(ScopeName.Create(Name), cancellationToken);
            if (editor is null)
                return NotFound();
            Editor = editor;
            return Page();
        }

        bool success = await apiScopeEditorService.UpdateBasicsAsync(
            new UpdateApiScopeBasicsCommand(
                ScopeName.Create(Name),
                Input.DisplayName,
                Input.Description,
                Input.Enabled,
                Input.Required,
                Input.Emphasize,
                Input.ShowInDiscoveryDocument),
            cancellationToken);
        if (!success)
            return NotFound();

        return RedirectToPage(new { name = Name });
    }

    public async Task<IActionResult> OnPostAddClaimAsync([FromQuery] string name, string claimType,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name)) return NotFound();

        bool success = await apiScopeEditorService.AddClaimAsync(ScopeName.Create(name),
            Services.Validation.ClaimType.Create(claimType),
            cancellationToken);
        if (!success)
            return NotFound();

        return RedirectToPage(new { name });
    }

    public async Task<IActionResult> OnPostRemoveClaimAsync([FromQuery] string name, string claimType,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name)) return NotFound();

        bool success = await apiScopeEditorService.RemoveClaimAsync(ScopeName.Create(name),
            Services.Validation.ClaimType.Create(claimType), cancellationToken);
        if (!success)
            return NotFound();

        return RedirectToPage(new { name });
    }
}