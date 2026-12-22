using FieldSales.Identity.Pages.Admin.Apis;
using FieldSales.Identity.Services.Apis;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.SecretReveals;
using FieldSales.Identity.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Apis;

/// <summary>
///     Unit tests for <see cref="EditorModel" /> handler logic, exercised directly against a
///     mocked <see cref="IApiResourceEditorService" /> (no HTTP pipeline involved).
/// </summary>
[Trait("Category", "Unit")]
public class ApiResourceEditorPageModelTests
{
    private static ApiResourceEditorModel MakeEditor(string name = "sales.api", bool isNew = false) => new()
    {
        IsNew = isNew,
        Name = name,
        DisplayName = "Sales API",
        Description = "Desc",
        Enabled = true,
        Secrets = new List<ApiResourceSecretItem>(),
        Scopes = new List<string>(),
        Claims = new List<string>()
    };

    private static EditorModel CreateModel(
        Mock<IApiResourceEditorService> service,
        Mock<ISecretRevealService>? revealService = null) =>
        new(service.Object, revealService?.Object ?? UnconfiguredSecretRevealService.Instance);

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

    // ---------- OnGetAsync ----------

    [Fact]
    public async Task OnGetAsync_NoName_ReturnsEmptyCreateModeEditorOnBasicsTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = null;
        model.Tab = "secrets";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.True(model.Editor.IsNew);
        Assert.Equal("basics", model.Tab);
        mock.Verify(s => s.GetForEditAsync(It.IsAny<ScopeName>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnGetAsync_NameResolvesToResource_PopulatesEditor()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("Sales API", model.Basics.DisplayName);
    }

    [Fact]
    public async Task OnGetAsync_NameDoesNotResolve_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("missing"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(default(ApiResourceEditorModel));

        EditorModel model = CreateModel(mock);
        model.Name = "missing";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData("secrets", "secrets")]
    [InlineData("SCOPES", "scopes")]
    [InlineData("claims", "claims")]
    [InlineData("bogus", "basics")]
    [InlineData(null, "basics")]
    public async Task OnGetAsync_TabQueryString_NormalizesToKnownTab(string? requestedTab, string expectedTab)
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Tab = requestedTab!;

        await model.OnGetAsync(CancellationToken.None);

        Assert.Equal(expectedTab, model.Tab);
    }

    // ---------- OnPostSaveBasicsAsync ----------

    [Fact]
    public async Task OnPostSaveBasicsAsync_Success_RedirectsToEditorWithSavedNameAndBasicsTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.SucceededResult());

        EditorModel model = CreateModel(mock);
        model.Name = null;
        model.Basics = new BasicsInputModel { Name = "new.api" };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("new.api", redirect.RouteValues!["name"]);
        Assert.Equal("basics", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task OnPostSaveBasicsAsync_NameCollision_SetsErrorAndRedisplaysPage()
    {
        ApiResourceEditorModel editor = MakeEditor("original.api");
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("original.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.ConflictResult("Basics.Name",
                "An API resource named 'taken.api' already exists."));

        EditorModel model = CreateModel(mock);
        model.Name = "original.api";
        model.Basics = new BasicsInputModel { Name = "taken.api" };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.IsValid);
        Assert.True(model.ModelState.ContainsKey("Basics.Name"));
    }

    [Fact]
    public async Task OnPostSaveBasicsAsync_OriginalResourceNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.NotFoundResult());

        EditorModel model = CreateModel(mock);
        model.Name = "gone.api";
        model.Basics = new BasicsInputModel { Name = "gone.api" };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- OnPostAddSecretAsync ----------

    [Fact]
    public async Task OnPostAddSecretAsync_Success_StoresOnlyOpaqueHandleAndRedirectsToSecretsTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AddSecretAsync(It.IsAny<AddApiResourceSecretCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResourceAddSecretResult.Succeeded("the-plaintext-secret"));

        var reveals = new Mock<ISecretRevealService>();
        reveals.Setup(service => service.IssueAsync(
                new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"),
                "the-plaintext-secret",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretRevealTicket(SecretRevealHandle.Create("opaque-handle"),
                DateTimeOffset.UtcNow.AddMinutes(5)));

        EditorModel model = CreateModel(mock, reveals);
        model.Name = "sales.api";
        model.Secret = new SecretInputModel { Description = "desc" };

        IActionResult result = await model.OnPostAddSecretAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("secrets", redirect.RouteValues!["tab"]);
        Assert.Null(model.GeneratedSecret);
        Assert.Equal("opaque-handle", model.SecretRevealHandle);
    }

    [Fact]
    public async Task OnPostAddSecretAsync_ResourceNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AddSecretAsync(It.IsAny<AddApiResourceSecretCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResourceAddSecretResult.NotFound);

        EditorModel model = CreateModel(mock);
        model.Name = "missing";

        IActionResult result = await model.OnPostAddSecretAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- OnPostDeleteAsync ----------

    [Fact]
    public async Task OnPostDeleteAsync_Success_RedirectsToIndexPage()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.DeleteAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDeleteAsync("DELETE", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
    }

    [Fact]
    public async Task OnPostDeleteAsync_ResourceNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.DeleteAsync(ScopeName.Create("missing"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock);
        model.Name = "missing";

        IActionResult result = await model.OnPostDeleteAsync("DELETE", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- OnPostEnableAsync / OnPostDisableAsync ----------

    [Fact]
    public async Task OnPostDisableAsync_Success_RedirectsToBasicsTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("sales.api"), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDisableAsync("DISABLE", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("basics", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task OnPostDeleteAsync_InvalidConfirmation_RedirectsWithoutDeleting()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDeleteAsync("delete", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.api", redirect.RouteValues!["name"]);
        Assert.Contains("Type DELETE", model.ErrorMessage);
        mock.Verify(s => s.DeleteAsync(It.IsAny<ScopeName>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnPostEnableAsync_ResourceNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("missing"), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock);
        model.Name = "missing";

        IActionResult result = await model.OnPostEnableAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- Scope & claim handlers ----------

    [Fact]
    public async Task OnPostAttachScopeAsync_Success_RedirectsToScopesTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AttachScopeAsync(ScopeName.Create("sales.api"), ScopeName.Create("sales.read"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.AttachScope = new AttachScopeInputModel { ScopeName = "sales.read" };

        IActionResult result = await model.OnPostAttachScopeAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("scopes", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task OnPostDetachScopeAsync_ScopeNotAttached_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.DetachScopeAsync(ScopeName.Create("sales.api"), ScopeName.Create("sales.read"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDetachScopeAsync("sales.read", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task OnPostAddClaimAsync_Success_RedirectsToClaimsTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AddClaimAsync(It.IsAny<AddApiResourceClaimCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Claim = new ClaimInputModel { ClaimType = "department" };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("claims", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task OnPostRemoveClaimAsync_ValidationFailure_ReloadsEditorAndRedisplaysClaimsTab()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s =>
                s.RemoveClaimAsync(ScopeName.Create("sales.api"), ClaimType.Create("sub"),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure("Claim.ClaimType", "The sub claim cannot be removed."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Tab = "basics";

        IActionResult result = await model.OnPostRemoveClaimAsync("sub", CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("claims", model.Tab);
        Assert.Equal("The sub claim cannot be removed.",
            model.ModelState["Claim.ClaimType"]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public async Task OnPostRevokeSecretAsync_ValidationFailure_ReloadsEditorAndRedisplaysSecretsTab()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.RevokeSecretAsync(ScopeName.Create("sales.api"), 17, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure(string.Empty, "The secret cannot be revoked."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostRevokeSecretAsync(17, "REVOKE", CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("secrets", model.Tab);
        Assert.Equal("The secret cannot be revoked.", model.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
    }

    // ---------- OnPostSaveBasicsAsync (validation failure) ----------

    [Fact]
    public async Task Should_ReloadEditorAndAddModelError_When_SaveBasicsReturnsValidationFailure()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.ValidationFailure("Basics.Name", "The Name field is required."));

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Tab = "secrets";
        model.Basics = new BasicsInputModel { Name = string.Empty };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("basics", model.Tab);
        Assert.False(model.ModelState.IsValid);
        Assert.Contains("The Name field is required.", model.ModelState["Basics.Name"]!.Errors.Select(e => e.ErrorMessage));
    }

    [Fact]
    public async Task OnPostSaveBasicsAsync_StronglyTypedValidationErrors_AddsFieldErrorsToModelState()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var validationErrors = new ApiResourceBasicsValidationErrors();
        validationErrors.AddNameError("Name is required.");
        validationErrors.AddDisplayNameError("Display name is invalid.");
        validationErrors.AddDescriptionError("Description is too long.");

        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.ValidationFailure(validationErrors));

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Basics = new BasicsInputModel { Name = string.Empty };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.IsValid);
        Assert.True(model.ModelState.ContainsKey("Basics.Name"));
        Assert.True(model.ModelState.ContainsKey("Basics.DisplayName"));
        Assert.True(model.ModelState.ContainsKey("Basics.Description"));
    }

    // ---------- OnPostCreateScopeAsync ----------

    [Fact]
    public async Task OnPostCreateScopeAsync_NameCollision_SetsErrorAndRedisplaysPage()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());
        mock.Setup(s => s.CreateScopeAsync(It.IsAny<CreateApiResourceScopeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ConflictResult("CreateScope.ScopeName",
                "A scope named 'taken.scope' already exists."));

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.CreateScope = new CreateScopeInputModel { ScopeName = "taken.scope" };

        IActionResult result = await model.OnPostCreateScopeAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.IsValid);
        Assert.True(model.ModelState.ContainsKey("CreateScope.ScopeName"));
    }

    [Fact]
    public async Task OnPostCreateScopeAsync_ResourceNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.CreateScopeAsync(It.IsAny<CreateApiResourceScopeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock);
        model.Name = "missing";
        model.CreateScope = new CreateScopeInputModel { ScopeName = "new.scope" };

        IActionResult result = await model.OnPostCreateScopeAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- Characterization tests for mutation handlers ----------

    [Fact]
    public async Task OnPostRevokeSecretAsync_MissingName_ReturnsNotFoundBeforeCheckingConfirmation()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = " ";

        IActionResult result = await model.OnPostRevokeSecretAsync(17, "wrong", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Null(model.ErrorMessage);
        mock.Verify(s => s.RevokeSecretAsync(It.IsAny<ScopeName>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostRevokeSecretAsync_InvalidConfirmation_RedirectsToSecretsTabWithError()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostRevokeSecretAsync(17, "revoke", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.api", redirect.RouteValues!["name"]);
        Assert.Equal("secrets", redirect.RouteValues!["tab"]);
        Assert.Equal("Type REVOKE to confirm secret revocation.", model.ErrorMessage);
        mock.Verify(s => s.RevokeSecretAsync(It.IsAny<ScopeName>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostRevokeSecretAsync_ResourceNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.RevokeSecretAsync(ScopeName.Create("missing"), 17, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock);
        model.Name = "missing";

        IActionResult result = await model.OnPostRevokeSecretAsync(17, "REVOKE", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task OnPostRevokeSecretAsync_Success_RedirectsToSecretsTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.RevokeSecretAsync(ScopeName.Create("sales.api"), 17, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostRevokeSecretAsync(17, "REVOKE", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.api", redirect.RouteValues!["name"]);
        Assert.Equal("secrets", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task OnPostEnableAsync_MissingName_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = null;

        IActionResult result = await model.OnPostEnableAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        mock.Verify(s => s.SetEnabledAsync(It.IsAny<ScopeName>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostEnableAsync_Success_RedirectsToBasicsTab()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("sales.api"), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostEnableAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.api", redirect.RouteValues!["name"]);
        Assert.Equal("basics", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task OnPostEnableAsync_ValidationFailure_ReloadsEditorAndRedisplaysBasicsTab()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("sales.api"), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure(string.Empty, "The API resource cannot be enabled."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Tab = "secrets";

        IActionResult result = await model.OnPostEnableAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("basics", model.Tab);
        Assert.Equal("The API resource cannot be enabled.", model.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public async Task OnPostDisableAsync_MissingName_ReturnsNotFoundBeforeCheckingConfirmation()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = "";

        IActionResult result = await model.OnPostDisableAsync("wrong", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Null(model.ErrorMessage);
        mock.Verify(s => s.SetEnabledAsync(It.IsAny<ScopeName>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostDisableAsync_InvalidConfirmation_RedirectsToBasicsTabWithError()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDisableAsync("disable", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.api", redirect.RouteValues!["name"]);
        Assert.Equal("basics", redirect.RouteValues!["tab"]);
        Assert.Equal("Type DISABLE to confirm disabling this API resource.", model.ErrorMessage);
        mock.Verify(s => s.SetEnabledAsync(It.IsAny<ScopeName>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostDisableAsync_ResourceNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("missing"), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock);
        model.Name = "missing";

        IActionResult result = await model.OnPostDisableAsync("DISABLE", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task OnPostDisableAsync_ValidationFailure_ReloadsEditorAndRedisplaysBasicsTab()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("sales.api"), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure(string.Empty, "The API resource cannot be disabled."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Tab = "secrets";

        IActionResult result = await model.OnPostDisableAsync("DISABLE", CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("basics", model.Tab);
        Assert.Equal("The API resource cannot be disabled.", model.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public async Task OnPostDeleteAsync_MissingName_ReturnsNotFoundBeforeCheckingConfirmation()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock);
        model.Name = null;

        IActionResult result = await model.OnPostDeleteAsync("wrong", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Null(model.ErrorMessage);
        mock.Verify(s => s.DeleteAsync(It.IsAny<ScopeName>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnPostDeleteAsync_ValidationFailure_ReloadsEditorAndRedisplaysBasicsTab()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.DeleteAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure(string.Empty, "The API resource cannot be deleted."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock);
        model.Name = "sales.api";
        model.Tab = "secrets";

        IActionResult result = await model.OnPostDeleteAsync("DELETE", CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("basics", model.Tab);
        Assert.Equal("The API resource cannot be deleted.", model.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
    }
}