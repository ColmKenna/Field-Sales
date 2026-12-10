using System.Net;
using FieldSales.Web.Catalogue;
using FieldSales.Web.Directory;
using FieldSales.Web.Presentation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class FormPresentationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachNormalization_DiscardsStaleBinderErrorsButPreservesOtherInputs(bool legacy)
    {
        ModelStateDictionary state = new();
        state.AddModelError("QuantityStep", "not numeric");
        state.AddModelError("MinimumQuantity", "not numeric");
        state.AddModelError("Name", "required");
        state.SetModelValue("Name", "entered", "entered");
        ProductUnitForm value = ProductUnitForm.Normalize(state, legacy ? "" : "Each", 1, 2, legacy);
        Assert.Equal("Each", value.Unit);
        Assert.Null(value.Step);
        Assert.Null(value.Minimum);
        Assert.False(state.ContainsKey("QuantityStep"));
        Assert.False(state.ContainsKey("MinimumQuantity"));
        Assert.Equal("entered", state["Name"]!.AttemptedValue);
        Assert.Single(state["Name"]!.Errors);
    }

    [Fact]
    public void EditingWithoutUnit_DoesNotApplyLegacyCreationFallback()
    {
        ModelStateDictionary state = new();
        ProductUnitForm value = ProductUnitForm.Normalize(state, "", 1, 2);
        ProductUnitForm.ValidatePreview(state, value.Unit);
        Assert.Equal("", value.Unit);
        Assert.Single(state["Unit"]!.Errors);
    }

    [Fact]
    public void ErrorMapping_PreservesSummaryErrors()
    {
        ModelStateDictionary state = new();
        state.AddErrors(new Dictionary<string, string[]> { [""] = ["summary"], ["Name"] = ["field"] });
        Assert.Equal("summary", state[""]!.Errors.Single().ErrorMessage);
        Assert.Equal("field", state["Name"]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public void KeepOnly_KeepsTheNamedFieldsTheirMembersAndRows_AndDropsTheRest()
    {
        ModelStateDictionary state = new();
        foreach (string key in new[] { "Breaks", "Breaks[0].Price", "Terms.Name", "BasePrice", "BasePriceNote", "Find", "id", "" })
            state.AddModelError(key, "error");

        state.KeepOnly("Breaks", "Terms", "Find");

        Assert.Equal(["Breaks", "Breaks[0].Price", "Find", "Terms.Name"], state.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ErrorMapping_WithAPrefix_PrefixesBareFieldsOnly()
    {
        ModelStateDictionary state = new();
        state.AddErrors(new Dictionary<string, string[]>
        {
            [""] = ["summary"], ["Value"] = ["bare", "second"], ["Attribute.NameId"] = ["prefixed"]
        }, "Attribute");

        Assert.Equal(["", "Attribute.NameId", "Attribute.Value"], state.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["bare", "second"], state["Attribute.Value"]!.Errors.Select(error => error.ErrorMessage));
        Assert.Equal("prefixed", state["Attribute.NameId"]!.Errors.Single().ErrorMessage);
        Assert.Equal("summary", state[""]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public void ErrorMapping_WithAKeyMapper_PutsEveryMessageUnderItsMappedKeyInOrder()
    {
        ModelStateDictionary state = new();
        state.AddErrors(new Dictionary<string, string[]> { ["reason"] = ["first", "second"], ["other"] = ["third"] },
            field => field == "reason" ? "Reason" : string.Empty);

        Assert.Equal(["first", "second"], state["Reason"]!.Errors.Select(error => error.ErrorMessage));
        Assert.Equal("third", state[""]!.Errors.Single().ErrorMessage);
    }

    [Theory]
    [InlineData(CreateCategoryStatus.Duplicate, "A category with this name already exists here.")]
    [InlineData(CreateCategoryStatus.Invalid, "Enter a category name of up to 200 characters.")]
    public void CategoryCreation_ShowsTheRefusalUnderTheField(CreateCategoryStatus status, string message)
    {
        ModelStateDictionary state = new();
        Assert.True(state.AddCreationError(status, "Name"));
        Assert.Equal(message, state["Name"]!.Errors.Single().ErrorMessage);
    }

    [Theory]
    [InlineData(RenameCategoryStatus.Duplicate, "A category with this name already exists here.")]
    [InlineData(RenameCategoryStatus.Invalid, "Enter a category name of up to 200 characters.")]
    public void CategoryRename_ShowsTheSameMessagesAsCreation(RenameCategoryStatus status, string message)
    {
        ModelStateDictionary state = new();
        Assert.True(state.AddRenameError(status, "RenameName"));
        Assert.Equal(message, state["RenameName"]!.Errors.Single().ErrorMessage);
    }

    [Theory]
    [InlineData(CreateCategoryStatus.ParentMissing)]
    [InlineData(CreateCategoryStatus.Unavailable)]
    public void CategoryCreation_LeavesOtherStatusesToThePage(CreateCategoryStatus status)
    {
        ModelStateDictionary state = new();
        Assert.False(state.AddCreationError(status, "Name"));
        Assert.Empty(state);
    }

    [Theory]
    [InlineData(RenameCategoryStatus.Missing)]
    [InlineData(RenameCategoryStatus.Unavailable)]
    public void CategoryRename_LeavesOtherStatusesToThePage(RenameCategoryStatus status)
    {
        ModelStateDictionary state = new();
        Assert.False(state.AddRenameError(status, "RenameName"));
        Assert.Empty(state);
    }

    [Theory]
    [InlineData("Name is taken.", "Name is taken.")]
    [InlineData(null, "This change could not be saved.")]
    public void ShowRefusal_PutsARefusalOnTheFormAndLetsThePageRender(string? error, string shown)
    {
        TestPage page = new();

        IActionResult? result = page.ShowRefusal(new DirectoryResult<object>(HttpStatusCode.Conflict, Error: error), "Name");

        Assert.Null(result);
        Assert.Equal(shown, page.ModelState["Name"]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public void ShowRefusal_ReturnsTheFailureAndAddsNothing_When_TheFailureIsNotARefusal()
    {
        TestPage page = new();

        IActionResult? result = page.ShowRefusal(new DirectoryResult<object>(HttpStatusCode.NotFound, Error: "gone"), "Name");

        Assert.IsType<NotFoundResult>(result);
        Assert.Empty(page.ModelState);
    }

    private sealed class TestPage : PageModel;
}
