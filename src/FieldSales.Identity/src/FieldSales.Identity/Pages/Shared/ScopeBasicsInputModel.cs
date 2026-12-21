using System.ComponentModel.DataAnnotations;
using FieldSales.Identity.Services.Validation;

namespace FieldSales.Identity.Pages.Shared;

public sealed class ScopeBasicsInputModel
{
    [StringLength(ValidationConstants.MaxDisplayNameLength)]
    [Display(Name = "Display Name")]
    public string? DisplayName { get; set; }

    [StringLength(ValidationConstants.MaxDescriptionLength)]
    public string? Description { get; set; }

    [Display(Name = "Enabled")]
    public bool Enabled { get; set; } = true;

    [Display(Name = "Required")]
    public bool Required { get; set; }

    [Display(Name = "Emphasize")]
    public bool Emphasize { get; set; }

    [Display(Name = "Show in Discovery Document")]
    public bool ShowInDiscoveryDocument { get; set; } = true;

    public static ScopeBasicsInputModel FromValues(
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument) => new()
    {
        DisplayName = displayName,
        Description = description,
        Enabled = enabled,
        Required = required,
        Emphasize = emphasize,
        ShowInDiscoveryDocument = showInDiscoveryDocument
    };
}
