using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.AccessibleForms;

/// <summary>
///     Marks a bound control that failed validation (WCAG 2.2 SC 3.3.1, 4.1.2): <c>aria-invalid="true"</c>, and its
///     validation message added to any <c>aria-describedby</c> the page already gives it, so a screen reader says what is
///     wrong when the control takes focus. A control the page already points at its own <c>-error</c> message keeps that
///     link, and a valid control is left as the page wrote it.
/// </summary>
[HtmlTargetElement("input", Attributes = ForAttributeName)]
[HtmlTargetElement("select", Attributes = ForAttributeName)]
[HtmlTargetElement("textarea", Attributes = ForAttributeName)]
public sealed class InvalidFieldTagHelper : TagHelper
{
    private const string ForAttributeName = "asp-for";
    private const string DescribedBy = "aria-describedby";

    // After the framework's input, select and textarea helpers (order -1000), which write the type and id.
    public override int Order => 0;

    [HtmlAttributeName(ForAttributeName)]
    public ModelExpression For { get; set; } = null!;

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (output.Attributes.TryGetAttribute("type", out TagHelperAttribute? type) &&
            string.Equals(AttributeText.Of(type.Value), "hidden", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string fullName = FieldErrors.FullName(ViewContext, For.Name);
        if (!FieldErrors.Has(ViewContext, fullName))
        {
            return;
        }

        output.Attributes.SetAttribute("aria-invalid", "true");
        string existing = output.Attributes.TryGetAttribute(DescribedBy, out TagHelperAttribute? describedBy) ? AttributeText.Of(describedBy.Value).Trim() : "";
        // A page that names its own message (the console's "role-name-error") already points the control at it.
        if (existing.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(token => token.EndsWith(FieldErrors.MessageIdSuffix, StringComparison.Ordinal)))
        {
            return;
        }

        string messageId = HtmlEncoder.Default.Encode(FieldErrors.MessageId(ViewContext, fullName));
        output.Attributes.SetAttribute(DescribedBy, new HtmlString($"{existing} {messageId}".Trim()));
    }
}
