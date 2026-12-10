using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FieldSales.Web.Presentation;

public static class CategoryErrors
{
    private const string Duplicate = "A category with this name already exists here.";
    private const string Invalid = "Enter a category name of up to 200 characters.";

    /// <summary>Shows a create refused as Duplicate or Invalid under <paramref name="field"/>. Returns false for any other
    /// status, which the page answers itself.</summary>
    public static bool AddCreationError(this ModelStateDictionary state, CreateCategoryStatus status, string field) =>
        state.AddCategoryError(status switch
        {
            CreateCategoryStatus.Duplicate => Duplicate,
            CreateCategoryStatus.Invalid => Invalid,
            _ => null
        }, field);

    /// <summary>Shows a rename refused as Duplicate or Invalid under <paramref name="field"/>, in the same words as a
    /// create. Returns false for any other status.</summary>
    public static bool AddRenameError(this ModelStateDictionary state, RenameCategoryStatus status, string field) =>
        state.AddCategoryError(status switch
        {
            RenameCategoryStatus.Duplicate => Duplicate,
            RenameCategoryStatus.Invalid => Invalid,
            _ => null
        }, field);

    private static bool AddCategoryError(this ModelStateDictionary state, string? message, string field)
    {
        if (message is null) return false;
        state.AddModelError(field, message);
        return true;
    }
}
