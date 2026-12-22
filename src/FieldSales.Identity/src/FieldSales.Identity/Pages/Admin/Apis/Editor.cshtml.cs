using FieldSales.Identity.Presentation;
using FieldSales.Identity.Services.Apis;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.SecretReveals;
using FieldSales.Identity.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Identity.Pages.Admin.Apis;

public sealed class EditorModel(
    IApiResourceEditorService apiResourceEditorService,
    ISecretRevealService secretRevealService) : PageModel
{
    private readonly IApiResourceEditorService apiResourceEditorService = apiResourceEditorService;
    private readonly ISecretRevealService secretRevealService = secretRevealService;

    [BindProperty(SupportsGet = true)] public string? Name { get; set; }
    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = EditorTab.Basics;

    public ApiResourceEditorModel Editor { get; private set; } = ApiResourceEditorModel.Empty();
    public List<string> AttachableScopeNames { get; private set; } = [];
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
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, ResourceName),
            SecretRevealHandle,
            cancellationToken);

        return Page();
    }

    public async Task<IActionResult> OnPostSaveBasicsAsync(CancellationToken cancellationToken = default)
    {
        var command = new SaveApiResourceBasicsCommand(
            Name is not null ? ScopeName.Create(Name) : null,
            ScopeName.Create(Basics.Name),
            Basics.DisplayName,
            Basics.Description);
        SaveApiResourceBasicsResult result =
            await apiResourceEditorService.SaveBasicsAsync(command, cancellationToken);

        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Succeeded)
            return await RedisplayWithErrorsAsync(() => AddErrorsToModelState(result), EditorTab.Basics,
                cancellationToken);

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
            return await RedisplayWithErrorsAsync(() => ModelState.AddErrors(result.Errors), EditorTab.Secrets,
                cancellationToken);

        SecretRevealHandle = await secretRevealService.IssueHandleAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, ResourceName),
            result.PlaintextSecret!,
            cancellationToken);
        return RedirectToEditorTab(EditorTab.Secrets);
    }

    public Task<IActionResult> OnPostRevokeSecretAsync(int secretId, string? confirmation = null,
        CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.RevokeSecretAsync(ResourceScopeName, secretId, cancellationToken),
            EditorTab.Secrets, cancellationToken, confirmation, ConfirmationWord.Revoke,
            "Type REVOKE to confirm secret revocation.");

    public Task<IActionResult> OnPostAttachScopeAsync(CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.AttachScopeAsync(ResourceScopeName,
                ScopeName.Create(AttachScope.ScopeName), cancellationToken),
            EditorTab.Scopes, cancellationToken);

    public Task<IActionResult> OnPostCreateScopeAsync(CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.CreateScopeAsync(
                new CreateApiResourceScopeCommand(ResourceScopeName, CreateScope.ScopeName,
                    CreateScope.ScopeDisplayName),
                cancellationToken),
            EditorTab.Scopes, cancellationToken);

    public Task<IActionResult> OnPostDetachScopeAsync(string scopeName,
        CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.DetachScopeAsync(ResourceScopeName, ScopeName.Create(scopeName),
                cancellationToken),
            EditorTab.Scopes, cancellationToken);

    public Task<IActionResult> OnPostAddClaimAsync(CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.AddClaimAsync(
                new AddApiResourceClaimCommand(ResourceScopeName, ClaimType.Create(Claim.ClaimType)),
                cancellationToken),
            EditorTab.Claims, cancellationToken);

    public Task<IActionResult> OnPostRemoveClaimAsync(string claimType,
        CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.RemoveClaimAsync(ResourceScopeName, ClaimType.Create(claimType),
                cancellationToken),
            EditorTab.Claims, cancellationToken);

    public Task<IActionResult> OnPostEnableAsync(CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.SetEnabledAsync(ResourceScopeName, true, cancellationToken),
            EditorTab.Basics, cancellationToken);

    public Task<IActionResult> OnPostDisableAsync(string? confirmation = null,
        CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.SetEnabledAsync(ResourceScopeName, false, cancellationToken),
            EditorTab.Basics, cancellationToken, confirmation, ConfirmationWord.Disable,
            "Type DISABLE to confirm disabling this API resource.");

    public Task<IActionResult> OnPostDeleteAsync(string? confirmation = null,
        CancellationToken cancellationToken = default) =>
        ExecuteEditorMutationAsync(
            () => apiResourceEditorService.DeleteAsync(ResourceScopeName, cancellationToken),
            EditorTab.Basics, cancellationToken, confirmation, ConfirmationWord.Delete,
            "Type DELETE to confirm deleting this API resource.",
            () => RedirectToPage("./Index"));

    private PageResult InitializeApiResourceEditor()
    {
        Editor = ApiResourceEditorModel.Empty();
        Tab = EditorTab.Basics;
        return Page();
    }

    private async Task<PageResult> RedisplayWithErrorsAsync(
        Action addErrors,
        string tab,
        CancellationToken cancellationToken = default)
    {
        addErrors();
        await PopulateEditorAsync(cancellationToken);
        Tab = tab;
        return Page();
    }

    private void AddErrorsToModelState(SaveApiResourceBasicsResult result)
    {
        if (result.ValidationErrors is not null)
            result.ValidationErrors.AddToModelState(ModelState);
        else
            ModelState.AddErrors(result.Errors);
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

    private async Task<IActionResult> ExecuteEditorMutationAsync(
        Func<Task<AdminMutationResult>> mutation,
        string tab,
        CancellationToken cancellationToken,
        string? confirmation = null,
        string? expectedConfirmation = null,
        string? confirmationErrorMessage = null,
        Func<IActionResult>? onSuccess = null)
    {
        if (!HasResourceName)
            return NotFound();

        if (expectedConfirmation is not null &&
            !FormPresentation.MatchesConfirmation(confirmation, expectedConfirmation))
            return RedirectToTabWithError(tab, confirmationErrorMessage!);

        AdminMutationResult result = await mutation();

        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Succeeded)
            return await RedisplayWithErrorsAsync(() => ModelState.AddErrors(result.Errors), tab, cancellationToken);

        return onSuccess is not null ? onSuccess() : RedirectToEditorTab(tab);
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
}