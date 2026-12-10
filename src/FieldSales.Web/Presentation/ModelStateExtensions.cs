using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FieldSales.Web.Presentation;

public static class ModelStateExtensions
{
    /// <summary>Puts an API refusal's messages on the form. A field gets <paramref name="prefix"/> in front unless it is the
    /// summary (empty) or already has it.</summary>
    public static void AddErrors(this ModelStateDictionary state,
        IReadOnlyDictionary<string, string[]> errors, string? prefix = null) =>
        state.AddErrors(errors, field => string.IsNullOrEmpty(field) || string.IsNullOrEmpty(prefix)
            || field.StartsWith(prefix + ".", StringComparison.Ordinal) ? field : $"{prefix}.{field}");

    /// <summary>Puts an API refusal's messages on the form under the key <paramref name="keyFor"/> gives each field, in
    /// the order the API sent them. Return <see cref="string.Empty"/> for the summary.</summary>
    public static void AddErrors(this ModelStateDictionary state,
        IReadOnlyDictionary<string, string[]> errors, Func<string, string> keyFor)
    {
        foreach ((string field, string[] messages) in errors)
        {
            string key = keyFor(field);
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
