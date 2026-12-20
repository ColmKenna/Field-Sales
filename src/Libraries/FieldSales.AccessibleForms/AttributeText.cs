using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;

namespace FieldSales.AccessibleForms;

internal static class AttributeText
{
    // An attribute is a string, or HTML content when a page mixes text with Razor or a framework helper merged classes
    // into it (whose ToString does not render). Either way, its HTML-encoded text.
    public static string Of(object? value)
    {
        if (value is IHtmlContent content)
        {
            using StringWriter writer = new();
            content.WriteTo(writer, HtmlEncoder.Default);
            return writer.ToString();
        }

        return HtmlEncoder.Default.Encode(value?.ToString() ?? "");
    }
}
