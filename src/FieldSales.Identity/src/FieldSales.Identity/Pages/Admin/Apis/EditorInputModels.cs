using System.ComponentModel.DataAnnotations;
using FieldSales.Identity.Services.Validation;

namespace FieldSales.Identity.Pages.Admin.Apis;

public sealed class BasicsInputModel
{
    [StringLength(ValidationConstants.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [StringLength(ValidationConstants.MaxDisplayNameLength)]
    public string? DisplayName { get; set; }

    [StringLength(ValidationConstants.MaxDescriptionLength)]
    public string? Description { get; set; }
}

public sealed class SecretInputModel
{
    [StringLength(ValidationConstants.MaxSecretDescriptionLength)]
    public string? Description { get; set; }

    public DateTime? Expiration { get; set; }
}

public sealed class AttachScopeInputModel
{
    public string ScopeName { get; set; } = string.Empty;
}

public sealed class CreateScopeInputModel
{
    [StringLength(ValidationConstants.MaxScopeNameLength)]
    public string ScopeName { get; set; } = string.Empty;

    [StringLength(ValidationConstants.MaxDisplayNameLength)]
    public string? ScopeDisplayName { get; set; }
}

public sealed class ClaimInputModel
{
    [StringLength(ValidationConstants.MaxClaimTypeLength)]
    public string ClaimType { get; set; } = string.Empty;
}
