using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.AccessibleForms;

/// <summary>
///     Gives a field's validation message the id its control points at with <c>aria-describedby</c>
///     (<see cref="InvalidFieldTagHelper"/>) and registers it with the active <see cref="AccessibleFormTagHelper"/>.
///     An id the page wrote itself is kept.
/// </summary>
[HtmlTargetElement("span", Attributes = ForAttributeName)]
[HtmlTargetElement("span", Attributes = ErrorForAttributeName)]
public sealed class FieldErrorMessageTagHelper : TagHelper
{
    private const string ForAttributeName = "asp-validation-for";
    private const string ErrorForAttributeName = "asp-error-for";
    private const string ErrorActiveAttributeName = "asp-error-active";

    public override int Order => 0;

    [HtmlAttributeName(ForAttributeName)]
    public ModelExpression? For { get; set; }

    [HtmlAttributeName(ErrorForAttributeName)]
    public string? ErrorFor { get; set; }

    [HtmlAttributeName(ErrorActiveAttributeName)]
    public bool ErrorActive { get; set; } = true;

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!ErrorActive)
        {
            output.SuppressOutput();
            return;
        }

        string? expression = !string.IsNullOrWhiteSpace(ErrorFor) ? ErrorFor : For?.Name;
        if (string.IsNullOrWhiteSpace(expression))
        {
            return;
        }

        string fullName = FieldErrors.FullName(ViewContext, expression);
        if (For is null)
        {
            string? message = FieldErrors.FirstMessage(ViewContext, fullName);
            if (message is null)
            {
                output.SuppressOutput();
                return;
            }

            string existingClasses = output.Attributes.TryGetAttribute("class", out TagHelperAttribute? classes)
                ? AttributeText.Of(classes.Value).Trim()
                : "";
            if (!existingClasses.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(HtmlHelper.ValidationMessageCssClassName, StringComparer.Ordinal))
            {
                output.Attributes.SetAttribute("class", new HtmlString($"{existingClasses} {HtmlHelper.ValidationMessageCssClassName}".Trim()));
            }

            output.Content.SetContent(message);
        }

        string id;
        if (output.Attributes.TryGetAttribute("id", out TagHelperAttribute? existingId) &&
            !string.IsNullOrWhiteSpace(AttributeText.Of(existingId.Value)))
        {
            id = AttributeText.Of(existingId.Value).Trim();
        }
        else
        {
            id = FieldErrors.MessageId(ViewContext, fullName);
            output.Attributes.SetAttribute("id", id);
        }

        if (output.TagName is not null)
        {
            FormErrorScope.Current(ViewContext, context)?.RegisterErrorId(id);
        }
    }
}
