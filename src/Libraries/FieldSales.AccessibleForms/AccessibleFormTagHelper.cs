using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.AccessibleForms;

/// <summary>
///     Coordinates <see cref="InvalidFieldTagHelper"/> and <see cref="FieldErrorMessageTagHelper"/> inside each
///     <c>&lt;form&gt;</c> so an invalid control never emits a dangling <c>aria-describedby</c> IDREF when a view omits
///     its validation message span (WCAG 2.2 SC 4.1.2, 1.3.1).
/// </summary>
[HtmlTargetElement("form")]
public sealed partial class AccessibleFormTagHelper : TagHelper
{
    // After the framework's FormTagHelper (order -1000), which initializes ViewContext.FormContext.
    public override int Order => 0;

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        FormErrorScope scope = new();
        TagHelperContent childContent;
        using (FormErrorScope.Push(ViewContext, context, scope))
        {
            childContent = await output.GetChildContentAsync();
        }

        if (!scope.HasTrackedDescribedByIds)
        {
            return;
        }

        HashSet<string>? missing = scope.MissingErrorIds();
        if (missing is null)
        {
            return;
        }

        string html = childContent.GetContent();
        missing.RemoveWhere(id => HasDomId(html, id));
        if (missing.Count == 0)
        {
            return;
        }

        string reconciled = DescribedByAttributeRegex().Replace(html, match =>
        {
            string value = match.Groups["value"].Value;
            string[] tokens = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!tokens.Any(missing.Contains))
            {
                return match.Value;
            }

            string[] remaining = tokens.Where(token => !missing.Contains(token)).ToArray();
            return remaining.Length == 0
                ? string.Empty
                : $"{match.Groups["leading"].Value}aria-describedby=\"{string.Join(' ', remaining)}\"";
        });

        output.Content.SetHtmlContent(reconciled);
    }

    private static bool HasDomId(string html, string id) =>
        Regex.IsMatch(html, $@"\bid\s*=\s*(?:""{Regex.Escape(id)}""|'{Regex.Escape(id)}')", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"(?<leading>\s*)aria-describedby=""(?<value>[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex DescribedByAttributeRegex();
}
