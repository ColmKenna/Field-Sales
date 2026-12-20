using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Mvc.TagHelpers;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.Web.Presentation;

/// <summary>
///     <c>&lt;div scroll-region="Orders"&gt;</c> around a table: a named region that scrolls sideways at 320px (WCAG 2.2
///     SC 1.4.10) and takes keyboard focus so it can be scrolled with the arrow keys (SC 2.1.1).
/// </summary>
[HtmlTargetElement("div", Attributes = "scroll-region")]
public sealed class ScrollRegionTagHelper : TagHelper
{
    /// <summary>What the region holds, read out when it takes focus.</summary>
    [HtmlAttributeName("scroll-region")]
    public string Label { get; set; } = "";

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (string.IsNullOrWhiteSpace(Label)) throw new InvalidOperationException("A scroll-region needs a label that says what it holds.");
        output.AddClass("table-scroll", HtmlEncoder.Default);
        output.Attributes.SetAttribute("role", "region");
        output.Attributes.SetAttribute("tabindex", "0");
        output.Attributes.SetAttribute("aria-label", Label);
    }
}
