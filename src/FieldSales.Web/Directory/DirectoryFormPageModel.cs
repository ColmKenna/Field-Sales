using FieldSales.Web.Presentation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Directory;

/// <summary>What the contact and location forms share: the Directory client, how a refused save is shown, and keeping a
/// record's current choice in a list that now offers only active ones.</summary>
public abstract class DirectoryFormPageModel(DirectoryApiClient directory) : PageModel
{
    protected DirectoryApiClient Directory => directory;

    /// <summary>Shows a refused save on the form and returns null, or returns any other failure as its status.
    /// <paramref name="fieldMap"/> renames the API's field to this form's; null puts the error at form level.</summary>
    protected virtual IActionResult? AddSaveError<T>(DirectoryResult<T> result, Func<string?, string?>? fieldMap = null) =>
        this.ShowRefusal(result, (fieldMap is null ? result.Field : fieldMap(result.Field)) ?? string.Empty);

    /// <summary>The active choices, plus the record's current one when it has been retired since, so an edit can keep it.</summary>
    protected static IReadOnlyList<T> Including<T>(IReadOnlyList<T> choices, T? current, Func<T, Guid> id) where T : class =>
        current is null || choices.Any(choice => id(choice) == id(current)) ? choices : [.. choices, current];
}
