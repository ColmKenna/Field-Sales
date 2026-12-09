using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FieldSales.Web.Presentation;

public static class ModelStateExtensions
{
    public static void AddErrors(this ModelStateDictionary state,
        IReadOnlyDictionary<string, string[]> errors, string? prefix = null)
    {
        foreach ((string field, string[] messages) in errors)
        {
            string key = string.IsNullOrEmpty(field) || string.IsNullOrEmpty(prefix)
                || field.StartsWith(prefix + ".", StringComparison.Ordinal) ? field : $"{prefix}.{field}";
            foreach (string message in messages) state.AddModelError(key, message);
        }
    }

    /// <summary>Drops every entry except those for the named fields (and their members or rows), so a page with several
    /// forms validates only the fields the submitted form posts.</summary>
    public static void KeepOnly(this ModelStateDictionary state, params string[] fields)
    {
        foreach (string key in state.Keys.Where(key => !fields.Any(field => key == field
                     || key.StartsWith(field + ".", StringComparison.Ordinal)
                     || key.StartsWith(field + "[", StringComparison.Ordinal))).ToArray())
            state.Remove(key);
    }
}
