using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FieldSales.AccessibleForms;

/// <summary>
///     Where a bound field's validation message lives and whether it has one. The control and the message are rendered
///     by different tag helpers, so both take the message's id from here.
/// </summary>
public static class FieldErrors
{
    public const string MessageIdSuffix = "-error";

    /// <summary>The model state key for <paramref name="expression"/>, prefixed as the form posts it.</summary>
    public static string FullName(ViewContext viewContext, string expression) =>
        viewContext.ViewData.TemplateInfo.GetFullHtmlFieldName(expression);

    /// <summary>The id of the field's validation message: the control's own id followed by <c>-error</c>.</summary>
    public static string MessageId(ViewContext viewContext, string fullName) =>
        TagBuilder.CreateSanitizedId(fullName, DotReplacement(viewContext)) + MessageIdSuffix;

    // The same replacement the framework uses for the control's id, so "Input.Name" becomes "Input_Name-error".
    private static string DotReplacement(ViewContext viewContext) =>
        viewContext.HttpContext?.RequestServices?.GetService<IOptions<MvcViewOptions>>()?.Value.HtmlHelperOptions.IdAttributeDotReplacement ?? "_";

    public static bool Has(ViewContext viewContext, string fullName) =>
        viewContext.ViewData.ModelState.TryGetValue(fullName, out var entry) && entry.Errors.Count > 0;

    public static string? FirstMessage(ViewContext viewContext, string fullName) =>
        viewContext.ViewData.ModelState.TryGetValue(fullName, out var entry)
            ? entry.Errors.Select(error => error.ErrorMessage).FirstOrDefault(message => !string.IsNullOrWhiteSpace(message))
            : null;
}
