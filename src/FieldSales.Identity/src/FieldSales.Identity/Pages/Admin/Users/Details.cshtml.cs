using System.Text.Json;
using FieldSales.Identity.Presentation;
using FieldSales.Identity.Services.Validation;
using System.Security.Claims;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Identity.Pages.Admin.Users;

public sealed class DetailsModel(IUserDetailsService userDetailsService) : PageModel
{
    private readonly IUserDetailsService userDetailsService = userDetailsService;

    [BindProperty(SupportsGet = true)] public string Id { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = "overview";

    public UserDetailsModel Account { get; private set; } = default!;

    /// <summary>
    ///     The roles this user could still be given, in the order the service lists all
    ///     roles. Empty until the account loads.
    /// </summary>
    public IReadOnlyList<string> UnassignedRoles { get; private set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ErrorMessage { get; set; }

    [TempData] public string? WarningMessage { get; set; }

    [TempData] public string? FieldValidationErrors { get; set; }

    public string? Role { get; set; }

    public string? ClaimType { get; set; }

    public string? ClaimValue { get; set; }

    [BindProperty] public string? DeleteConfirmation { get; set; }

    private string? CurrentUserId => HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
                                     ?? HttpContext.User.FindFirstValue("sub");

    private UserId TargetUserId => UserId.Create(Id);

    private UserId? CurrentUser => CurrentUserId is { } currentUserId
        ? UserId.Create(currentUserId)
        : null;

    private UserActionContext Context => new(TargetUserId, CurrentUser);

    private bool HasUserId => !string.IsNullOrWhiteSpace(Id);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        UserDetailsModel? user = await userDetailsService.GetUserDetailsAsync(Context, cancellationToken);
        if (user is null)
            return NotFound();

        Account = user;
        UnassignedRoles = user.AllRoles.Except(user.AssignedRoles).ToList();
        RestoreFieldValidationErrors();
        return Page();
    }

    public async Task<IActionResult> OnPostUnlockAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        UserUnlockResult result = await userDetailsService.UnlockUserAsync(TargetUserId, cancellationToken);
        if (result.Status == UserUnlockStatus.NotFound)
            return NotFound();

        if (result.Status == UserUnlockStatus.Failed)
        {
            ErrorMessage = result.Errors.Count == 0
                ? "Unable to unlock the user account."
                : $"Unable to unlock the user account: {string.Join(" ", result.Errors)}";
            return RedirectToUserTab("overview");
        }

        StatusMessage = "User account has been unlocked successfully.";
        return RedirectToUserTab("overview");
    }

    public async Task<IActionResult> OnPostAddRoleAsync(string role, CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        RoleChangeResult result = await userDetailsService.AddRoleAsync(TargetUserId, role, cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();

            ErrorMessage = result.ErrorMessage;
            SetFieldErrors((nameof(Role), result.ErrorMessage ?? "Unable to assign the selected role."));
        }
        else
            StatusMessage = $"Role '{role}' added.";

        return RedirectToUserTab("roles");
    }

    public async Task<IActionResult> OnPostRemoveRoleAsync(string role, CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        RoleChangeResult result = await userDetailsService.RemoveRoleAsync(TargetUserId, role, cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();

            ErrorMessage = result.ErrorMessage;
        }
        else
            StatusMessage = $"Role '{role}' removed.";

        return RedirectToUserTab("roles");
    }

    public async Task<IActionResult> OnPostAddClaimAsync(string claimType, string claimValue,
        CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        ClaimChangeResult result =
            await userDetailsService.AddClaimAsync(TargetUserId, new UserClaim(claimType, claimValue),
                cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();

            ErrorMessage = result.ErrorMessage;
            string claimError = result.ErrorMessage ?? "Unable to add the claim.";
            if (string.IsNullOrWhiteSpace(claimType) && string.IsNullOrWhiteSpace(claimValue))
                SetFieldErrors((nameof(ClaimType), claimError), (nameof(ClaimValue), claimError));
            else if (string.IsNullOrWhiteSpace(claimValue))
                SetFieldErrors((nameof(ClaimValue), claimError));
            else
                SetFieldErrors((nameof(ClaimType), claimError));
        }
        else
            StatusMessage = "Claim added.";

        return RedirectToUserTab("claims");
    }

    public async Task<IActionResult> OnPostRemoveClaimAsync(string claimType, string claimValue,
        CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        ClaimChangeResult result = await userDetailsService.RemoveClaimAsync(TargetUserId,
            new UserClaim(claimType, claimValue), cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();

            ErrorMessage = result.ErrorMessage;
        }
        else
            StatusMessage = "Claim removed.";

        return RedirectToUserTab("claims");
    }

    public async Task<IActionResult> OnPostRevokeUserAccessAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        UserAccessRevokeResult result = await userDetailsService.RevokeUserAccessAsync(Context, cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();

            ErrorMessage = result.ErrorMessage;
        }
        else
        {
            StatusMessage = result.RevokedGrantCount == 0
                ? "Access was revoked. No persisted grants were present."
                : $"Access was revoked and {result.RevokedGrantCount} persisted grant(s) were removed.";
            WarningMessage = result.WarningMessage;
        }

        return RedirectToUserTab("access");
    }

    public async Task<IActionResult> OnPostSuspendAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        UserSuspendResult result = await userDetailsService.SuspendUserAsync(Context, cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();
            ErrorMessage = result.ErrorMessage;
        }
        else
            StatusMessage = "User account has been suspended indefinitely.";

        return RedirectToUserTab("danger");
    }

    public async Task<IActionResult> OnPostDeleteAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        if (!FormPresentation.MatchesConfirmation(DeleteConfirmation, "DELETE"))
        {
            const string confirmationError = "Type DELETE exactly to confirm permanent deletion.";
            ErrorMessage = confirmationError;
            SetFieldErrors((nameof(DeleteConfirmation), confirmationError));
            return RedirectToUserTab("danger");
        }

        UserDeleteResult result = await userDetailsService.DeleteUserAsync(Context, cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();
            ErrorMessage = result.ErrorMessage;
            return RedirectToUserTab("danger");
        }

        StatusMessage = "User account was successfully deleted.";
        return RedirectToPage("./Index");
    }

    private void SetFieldErrors(params (string Key, string Message)[] errors)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach ((string key, string message) in errors)
            map[key] = message;

        FieldValidationErrors = JsonSerializer.Serialize(map);
    }

    private void RestoreFieldValidationErrors()
    {
        if (string.IsNullOrEmpty(FieldValidationErrors))
            return;

        Dictionary<string, string>? errors = JsonSerializer.Deserialize<Dictionary<string, string>>(FieldValidationErrors);
        if (errors is null)
            return;

        foreach ((string key, string message) in errors)
            ModelState.AddModelError(key, message);
    }

    private RedirectToPageResult RedirectToUserTab(string tab) =>
        RedirectToPage(new { id = Id, tab });
}