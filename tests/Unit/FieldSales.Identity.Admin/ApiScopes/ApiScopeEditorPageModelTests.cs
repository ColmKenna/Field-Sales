using FieldSales.Identity.Pages.Admin.ApiScopes;
using FieldSales.Identity.Pages.Shared;
using FieldSales.Identity.Services.ApiScopes;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace FieldSales.Identity.Admin.Tests.ApiScopes;

/// <summary>
///     Unit tests for <see cref="EditModel" /> handler logic, exercised directly against a
///     mocked <see cref="IApiScopeEditorService" /> (no HTTP pipeline involved).
/// </summary>
[Trait("Category", "Unit")]
public class ApiScopeEditorPageModelTests
{
    private static ApiScopeEditorModel MakeEditor(string name = "sales.scope") => new()
    {
        Name = name,
        DisplayName = "Sales Scope",
        Description = "Desc",
        Claims = new List<string>()
    };

    // ---------- OnGetAsync ----------

    [Fact]
    public async Task OnGetAsync_NameResolvesToScope_PopulatesEditorAndInput()
    {
        ApiScopeEditorModel editor = MakeEditor();
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.scope"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        var model = new EditModel(mock.Object) { Name = "sales.scope" };

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("Sales Scope", model.Input.DisplayName);
        Assert.Equal("Desc", model.Input.Description);
    }

    [Fact]
    public async Task OnGetAsync_NameDoesNotResolve_ReturnsNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("missing"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(default(ApiScopeEditorModel));

        var model = new EditModel(mock.Object) { Name = "missing" };

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task OnGetAsync_NoName_ReturnsNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();

        var model = new EditModel(mock.Object) { Name = string.Empty };

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        mock.Verify(s => s.GetForEditAsync(It.IsAny<ScopeName>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- OnPostSaveAsync ----------

    [Fact]
    public async Task OnPostSaveAsync_Valid_UpdatesBasicsAndRedirectsToSameScope()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.UpdateBasicsAsync(
                new UpdateApiScopeBasicsCommand(
                    ScopeName.Create("sales.scope"), "New Display", "New Desc", true, false, false, true),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var model = new EditModel(mock.Object)
        {
            Name = "sales.scope",
            Input = new ScopeBasicsInputModel { DisplayName = "New Display", Description = "New Desc" }
        };

        IActionResult result = await model.OnPostSaveAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.scope", redirect.RouteValues!["name"]);
        mock.Verify(s => s.UpdateBasicsAsync(
            new UpdateApiScopeBasicsCommand(
                ScopeName.Create("sales.scope"), "New Display", "New Desc", true, false, false, true),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnPostSaveAsync_ServiceReportsNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();
        var expectedCommand = new UpdateApiScopeBasicsCommand(
            ScopeName.Create("gone.scope"), null, null, true, false, false, true);
        mock.Setup(s => s.UpdateBasicsAsync(expectedCommand, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var model = new EditModel(mock.Object) { Name = "gone.scope", Input = new ScopeBasicsInputModel() };

        IActionResult result = await model.OnPostSaveAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        mock.Verify(s => s.UpdateBasicsAsync(expectedCommand, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnPostSaveAsync_InvalidModelState_RedisplaysPageWithoutCallingService()
    {
        ApiScopeEditorModel editor = MakeEditor();
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.scope"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        var model = new EditModel(mock.Object)
        {
            Name = "sales.scope",
            Input = new ScopeBasicsInputModel { DisplayName = new string('x', 500) }
        };
        model.ModelState.AddModelError("Input.DisplayName", "Too long");

        IActionResult result = await model.OnPostSaveAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        mock.Verify(
            s => s.UpdateBasicsAsync(It.IsAny<UpdateApiScopeBasicsCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ---------- OnPostAddClaimAsync ----------

    [Fact]
    public async Task OnPostAddClaimAsync_Success_RedirectsToSameScope()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.AddClaimAsync(ScopeName.Create("sales.scope"), ClaimType.Create("email"),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var model = new EditModel(mock.Object);

        IActionResult result = await model.OnPostAddClaimAsync("sales.scope", "email", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.scope", redirect.RouteValues!["name"]);
    }

    [Fact]
    public async Task OnPostAddClaimAsync_ScopeNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s =>
                s.AddClaimAsync(ScopeName.Create("missing"), ClaimType.Create("email"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var model = new EditModel(mock.Object);

        IActionResult result = await model.OnPostAddClaimAsync("missing", "email", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- OnPostRemoveClaimAsync ----------

    [Fact]
    public async Task OnPostRemoveClaimAsync_Success_RedirectsToSameScope()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.RemoveClaimAsync(ScopeName.Create("sales.scope"), ClaimType.Create("email"),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var model = new EditModel(mock.Object);

        IActionResult result = await model.OnPostRemoveClaimAsync("sales.scope", "email", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.scope", redirect.RouteValues!["name"]);
    }

    [Fact]
    public async Task OnPostRemoveClaimAsync_ScopeOrClaimNotFound_ReturnsNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.RemoveClaimAsync(ScopeName.Create("sales.scope"), ClaimType.Create("missing-claim"),
            It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var model = new EditModel(mock.Object);

        IActionResult result =
            await model.OnPostRemoveClaimAsync("sales.scope", "missing-claim", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }
}