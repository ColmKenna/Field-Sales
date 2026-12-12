using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    private static string? NormalizeNullableString(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void AddIdentifierError(
        ValidationErrorDictionary errors,
        string field,
        string displayName,
        string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            errors.AddError(field, $"{displayName} name is required.");
        else if (value.Length > ValidationConstants.MaxNameLength)
            errors.AddError(field, $"{displayName} name cannot exceed {ValidationConstants.MaxNameLength} characters.");
        else if (!ScopeValidationHelper.IsValidScopeName(value))
            errors.AddError(field, $"{displayName} name contains invalid characters.");
    }

    private static readonly string[] ResourceAndScopeConstraints =
    [
        "IX_ApiResources_Name",
        "IX_ApiScopes_Name",
        "IX_ApiResourceScopes_ApiResourceId_Scope",
        "ApiResources.Name",
        "ApiScopes.Name",
        "ApiResourceScopes.ApiResourceId, ApiResourceScopes.Scope"
    ];

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        string message = exception.InnerException?.Message ?? exception.Message;
        return ResourceAndScopeConstraints.Any(name => message.Contains(name, StringComparison.OrdinalIgnoreCase))
               && UniqueConstraintViolationDetector.IsUniqueConstraintViolation(exception);
    }
}
