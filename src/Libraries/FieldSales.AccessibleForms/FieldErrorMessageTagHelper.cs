using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.AccessibleForms;

/// <summary>
///     Gives a field's validation message the id its control points at with <c>aria-describedby</c>
///     (<see cref="InvalidFieldTagHelper"/>). An id the page wrote itself is kept.
/// </summary>
[HtmlTargetElement("span", Attributes = ForAttributeName)]
public sealed class FieldErrorMessageTagHelper : TagHelper
{
    private const string ForAttributeName = "asp-validation-for";

    public override int Order => 0;

    [HtmlAttributeName(ForAttributeName)]
    public ModelExpression For { get; set; } = null!;

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!output.Attributes.ContainsName("id"))
        {
            output.Attributes.SetAttribute("id", FieldErrors.MessageId(ViewContext, FieldErrors.FullName(ViewContext, For.Name)));
        }
    }
}
