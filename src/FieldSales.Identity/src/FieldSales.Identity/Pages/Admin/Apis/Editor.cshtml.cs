using FieldSales.Identity.Presentation;
using System.ComponentModel.DataAnnotations;
using FieldSales.Identity.Services.Apis;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.SecretReveals;
using FieldSales.Identity.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Identity.Pages.Admin.Apis;

public sealed class EditorModel : PageModel
{
    private readonly IApiResourceEditorService apiResourceEditorService;
    private readonly ISecretRevealService secretRevealService;

    // Retained for direct handler tests; runtime activation is pinned to the DI constructor
    // below so a deployed app can never silently omit the reveal service.
    public EditorModel(IApiResourceEditorService apiResourceEditorService)
        : this(apiResourceEditorService, UnconfiguredSecretRevealService.Instance)
    {
    }

    [ActivatorUtilitiesConstructor]
    public EditorModel(
        IApiResourceEditorService apiResourceEditorService,
        ISecretRevealService secretRevealService)
    {
        this.apiResourceEditorService = apiResourceEditorService;
        this.secretRevealService = secretRevealService;
    }

    [BindProperty(SupportsGet = true)] public string? Name { get; set; }

    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = EditorTab.Basics;

    public ApiResourceEditorModel Editor { get; private set; } = ApiResourceEditorModel.Empty();

    public List<string> AttachableScopeNames { get; private set; } = new();

    public string? GeneratedSecret { get; set; }

    [TempData(Key = SecretRevealPresentation.HandleKey)] public string? SecretRevealHandle { get; set; }

    [TempData] public string? ErrorMessage { get; set; }

    [BindProperty] public BasicsInputModel Basics { get; set; } = new();

    [BindProperty] public SecretInputModel Secret { get; set; } = new();

    [BindProperty] public AttachScopeInputModel AttachScope { get; set; } = new();

    [BindProperty] public CreateScopeInputModel CreateScope { get; set; } = new();

    [BindProperty] public ClaimInputModel Claim { get; set; } = new();

    private bool HasResourceName => !string.IsNullOrWhiteSpace(Name);
    private string ResourceName => Name!;
    private ScopeName ResourceScopeName => ScopeName.Create(ResourceName);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken = default)
    {
        Tab = NormalizeTab(Tab);

        if (!HasResourceName)
            return InitializeApiResourceEditor();

        ApiResourceEditorModel? editor =
            await apiResourceEditorService.GetForEditAsync(ResourceScopeName, cancellationToken);
        if (editor is null)
            return NotFound();

        Editor = editor;
        Basics = new BasicsInputModel
        {
            Name = editor.Name,
            DisplayName = editor.DisplayName,
            Description = editor.Description
        };

        if (Tab == EditorTab.Scopes)
            await LoadAttachableScopeNamesAsync(editor.Scopes, cancellationToken);

        GeneratedSecret = await secretRevealService.TryRevealAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, ResourceName), SecretRevealHandle, cancellationToken);

        return Page();
    }

    public async Task<IActionResult> OnPostSaveBasicsAsync(CancellationToken cancellationToken = default)
    {
        var command = new SaveApiResourceBasicsCommand(
            Name is not null ? ScopeName.Create(Name) : null,
            ScopeName.Create(Basics.Name),
            Basics.DisplayName,
            Basics.Description);
        SaveApiResourceBasicsResult
            result = await apiResourceEditorService.SaveBasicsAsync(command, cancellationToken);

        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Succeeded)
            return await RedisplayWithErrorsAsync(result, EditorTab.Basics, cancellationToken);

        return RedirectToPage(new { name = Basics.Name, tab = EditorTab.Basics });
    }

    public async Task<IActionResult> OnPostAddSecretAsync(CancellationToken cancellationToken = default)
    {
        if (!HasResourceName)
            return NotFound();

        var command = new AddApiResourceSecretCommand(ResourceScopeName, Secret.Description, Secret.Expiration);
        ApiResourceAddSecretResult result = await apiResourceEditorService.AddSecretAsync(command, cancellationToken);

        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Success)
            return await RedisplayWithErrorsAsync(result.Errors, EditorTab.Secrets, cancellationToken);

        SecretRevealHandle = await secretRevealService.IssueHandleAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, ResourceName),
            result.PlaintextSecret!,
            cancellationToken);
        return RedirectToEditorTab(EditorTab.Secrets);
    }

    public async Task<IActionResult> OnPostRevokeSecretAsync(int secretId, string? confirmation = null,
        CancellationToken cancellationToken = default)
    {
        if (!HasResourceName)
            return NotFound();

        if (!HasConfirmation(confirmation, ConfirmationWord.Revoke))
            return RedirectToTabWithError(EditorTab.Secrets, "Type REVOKE to confirm secret revocation.");

        AdminMutationResult result =
            await apiResourceEditorService.RevokeSecretAsync(ResourceScopeName, secretId, cancellationToken);
        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Succeeded)
            return await RedisplayWithErrorsAsync(result.Errors, EditorTab.Secrets, cancellationToken);

        return RedirectToEditorTab(EditorTab.Secrets);
    }

    public Task<IActionResult> OnPostAttachScopeAsync(CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.AttachScopeAsync(ResourceScopeName,
                ScopeName.Create(AttachScope.ScopeName), cancellationToken),
            EditorTab.Scopes,
            cancellationToken);

    public Task<IActionResult> OnPostCreateScopeAsync(CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.CreateScopeAsync(
                new CreateApiResourceScopeCommand(ResourceScopeName, CreateScope.ScopeName,
                    CreateScope.ScopeDisplayName),
                cancellationToken),
            EditorTab.Scopes,
            cancellationToken);

    public Task<IActionResult> OnPostDetachScopeAsync(string scopeName,
        CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.DetachScopeAsync(ResourceScopeName, ScopeName.Create(scopeName),
                cancellationToken),
            EditorTab.Scopes,
            cancellationToken);

    public Task<IActionResult> OnPostAddClaimAsync(CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.AddClaimAsync(
                new AddApiResourceClaimCommand(ResourceScopeName, ClaimType.Create(Claim.ClaimType)),
                cancellationToken),
            EditorTab.Claims,
            cancellationToken);

    public Task<IActionResult> OnPostRemoveClaimAsync(string claimType,
        CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.RemoveClaimAsync(ResourceScopeName, ClaimType.Create(claimType),
                cancellationToken),
            EditorTab.Claims,
            cancellationToken);

    public async Task<IActionResult> OnPostEnableAsync(CancellationToken cancellationToken = default)
    {
        if (!HasResourceName)
            return NotFound();

        AdminMutationResult result =
            await apiResourceEditorService.SetEnabledAsync(ResourceScopeName, true, cancellationToken);
        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        return RedirectToEditorTab(EditorTab.Basics);
    }

    public async Task<IActionResult> OnPostDisableAsync(string? confirmation = null,
        CancellationToken cancellationToken = default)
    {
        if (!HasResourceName)
            return NotFound();

        if (!HasConfirmation(confirmation, ConfirmationWord.Disable))
            return RedirectToTabWithError(EditorTab.Basics, "Type DISABLE to confirm disabling this API resource.");

        AdminMutationResult result =
            await apiResourceEditorService.SetEnabledAsync(ResourceScopeName, false, cancellationToken);
        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        return RedirectToEditorTab(EditorTab.Basics);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? confirmation = null,
        CancellationToken cancellationToken = default)
    {
        if (!HasResourceName)
            return NotFound();

        if (!HasConfirmation(confirmation, ConfirmationWord.Delete))
            return RedirectToTabWithError(EditorTab.Basics, "Type DELETE to confirm deleting this API resource.");

        AdminMutationResult result = await apiResourceEditorService.DeleteAsync(ResourceScopeName, cancellationToken);
        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        return RedirectToPage("./Index");
    }

    private PageResult InitializeApiResourceEditor()
    {
        Editor = ApiResourceEditorModel.Empty();
        Tab = EditorTab.Basics;
        return Page();
    }

    private async Task<IActionResult> RedisplayWithErrorsAsync(
        SaveApiResourceBasicsResult result,
        string tab,
        CancellationToken cancellationToken = default)
    {
        AddErrorsToModelState(result);
        await PopulateEditorAsync(cancellationToken);
        Tab = tab;
        return Page();
    }

    private void AddErrorsToModelState(SaveApiResourceBasicsResult result)
    {
        if (result.ValidationErrors is not null)
            result.ValidationErrors.AddToModelState(ModelState);
        else
            AddErrorsToModelState(result.Errors);
    }

    private void AddErrorsToModelState(IReadOnlyDictionary<string, string[]> errors)
    {
        ModelState.AddErrors(errors);
    }

    private RedirectToPageResult RedirectToTabWithError(string tab, string message)
    {
        ErrorMessage = message;
        return RedirectToEditorTab(tab);
    }

    private async Task PopulateEditorAsync(CancellationToken cancellationToken)
    {
        if (HasResourceName)
        {
            Editor = await apiResourceEditorService.GetForEditAsync(ResourceScopeName, cancellationToken) ??
                     ApiResourceEditorModel.Empty();
            await LoadAttachableScopeNamesAsync(Editor.Scopes, cancellationToken);
        }
        else
            Editor = ApiResourceEditorModel.Empty();
    }

    private async Task LoadAttachableScopeNamesAsync(
        IEnumerable<string> attachedScopeNames,
        CancellationToken cancellationToken)
    {
        List<string> allScopeNames = await apiResourceEditorService.GetAllApiScopeNamesAsync(cancellationToken) ?? [];
        AttachableScopeNames = allScopeNames.Where(scopeName => !attachedScopeNames.Contains(scopeName)).ToList();
    }

    private async Task<IActionResult> RedisplayWithErrorsAsync(
        IReadOnlyDictionary<string, string[]> errors,
        string tab,
        CancellationToken cancellationToken)
    {
        AddErrorsToModelState(errors);

        await PopulateEditorAsync(cancellationToken);
        Tab = tab;
        return Page();
    }

    private async Task<IActionResult> ExecuteEditorMutationAsync(
        Func<Task<AdminMutationResult>> mutation,
        string tab,
        CancellationToken cancellationToken)
    {
        if (!HasResourceName)
            return NotFound();

        AdminMutationResult result = await mutation();

        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Succeeded)
            return await RedisplayWithErrorsAsync(result.Errors, tab, cancellationToken);

        return RedirectToEditorTab(tab);
    }

    private RedirectToPageResult RedirectToEditorTab(string tab) =>
        RedirectToPage(new { name = ResourceName, tab });

    private static class EditorTab
    {
        public const string Basics = "basics";
        public const string Secrets = "secrets";
        public const string Scopes = "scopes";
        public const string Claims = "claims";
    }

    private static class ConfirmationWord
    {
        public const string Revoke = "REVOKE";
        public const string Disable = "DISABLE";
        public const string Delete = "DELETE";
    }

    private static string NormalizeTab(string? tab) =>
        tab?.ToLowerInvariant() switch
        {
            EditorTab.Secrets => EditorTab.Secrets,
            EditorTab.Scopes => EditorTab.Scopes,
            EditorTab.Claims => EditorTab.Claims,
            _ => EditorTab.Basics
        };

    private static bool HasConfirmation(string? confirmation, string expected) =>
        FormPresentation.MatchesConfirmation(confirmation, expected);

    public sealed class BasicsInputModel
    {
        [StringLength(ValidationConstants.MaxNameLength)]
        public string Name { get; set; } = string.Empty;

        [StringLength(ValidationConstants.MaxDisplayNameLength)]
        public string? DisplayName { get; set; }

        [StringLength(ValidationConstants.MaxDescriptionLength)]
        public string? Description { get; set; }
    }

    public sealed class SecretInputModel
    {
        [StringLength(ValidationConstants.MaxSecretDescriptionLength)]
        public string? Description { get; set; }

        public DateTime? Expiration { get; set; }
    }

    public sealed class AttachScopeInputModel
    {
        public string ScopeName { get; set; } = string.Empty;
    }

    public sealed class CreateScopeInputModel
    {
        [StringLength(ValidationConstants.MaxScopeNameLength)]
        public string ScopeName { get; set; } = string.Empty;

        [StringLength(ValidationConstants.MaxDisplayNameLength)]
        public string? ScopeDisplayName { get; set; }
    }

    public sealed class ClaimInputModel
    {
        [StringLength(ValidationConstants.MaxClaimTypeLength)]
        public string ClaimType { get; set; } = string.Empty;
    }

    private sealed class UnconfiguredSecretRevealService : ISecretRevealService
    {
        public static UnconfiguredSecretRevealService Instance { get; } = new();

        public Task<SecretRevealTicket> IssueAsync(
            SecretRevealTarget target,
            string plaintext,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The secret reveal service is not configured.");

        public Task<SecretRevealConsumeResult> ConsumeAsync(
            SecretRevealTarget target,
            SecretRevealHandle handle,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(SecretRevealConsumeResult.Unavailable());
    }
}