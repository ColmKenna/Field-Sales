using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.AccessibleForms;

/// <summary>
///     Leaves out a validation summary with nothing to say (WCAG 2.2 SC 4.1.3). The framework still writes an empty
///     summary when client validation is on, and pages mark summaries <c>role="alert"</c>, so an empty one is an alert
///     region drawn as an empty error box. These sites validate on the server only, so nothing fills it in later.
/// </summary>
[HtmlTargetElement("div", Attributes = "asp-validation-summary")]
public sealed class EmptyValidationSummaryTagHelper : TagHelper
{
    // After the framework's ValidationSummaryTagHelper (order -1000), which decides the class.
    public override int Order => 0;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (output.Attributes.TryGetAttribute("class", out TagHelperAttribute? classes) &&
            AttributeText.Of(classes.Value).Split(' ').Contains(HtmlHelper.ValidationSummaryValidCssClassName, StringComparer.Ordinal))
        {
            output.SuppressOutput();
        }
    }
}
