using FieldSales.AccessibleForms;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.Identity.Admin.Tests.Shared;

/// <summary>
///     Verifies that FieldSales.AccessibleForms emits matching id, aria-invalid, and aria-describedby
///     attributes for Identity admin fields while preserving existing helper-text references.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AccessibleFormsIdentityTagHelperTests
{
    private static readonly EmptyModelMetadataProvider Metadata = new();

    private static ViewContext CreateContext(params (string Field, string Message)[] errors)
    {
        ModelStateDictionary modelState = new();
        foreach ((string field, string message) in errors)
            modelState.AddModelError(field, message);

        return new ViewContext
        {
            HttpContext = new DefaultHttpContext(),
            ViewData = new ViewDataDictionary(Metadata, modelState)
        };
    }

    private static ModelExpression For(string name) =>
        new(name, Metadata.GetModelExplorerForType(typeof(string), null));

    private static TagHelperOutput Output(string tag, params (string Name, object Value)[] attributes) =>
        new(tag, new TagHelperAttributeList(attributes.Select(a => new TagHelperAttribute(a.Name, a.Value))),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

    private static TagHelperContext TagContext() =>
        new([], new Dictionary<object, object>(), "identity-test");

    private static string? Attribute(TagHelperOutput output, string name) =>
        output.Attributes.TryGetAttribute(name, out TagHelperAttribute? attribute)
            ? attribute.Value is IHtmlContent html ? html.ToString() : attribute.Value?.ToString()
            : null;

    [Theory]
    [InlineData("Input.ClientId", "client-id-help", "Input_ClientId-error")]
    [InlineData("ClaimType", "claim-type-help", "ClaimType-error")]
    [InlineData("DeleteConfirmation", "delete-user-desc", "DeleteConfirmation-error")]
    public void InvalidFieldAndMessageTagHelpers_EmitMatchingIdsAndPreserveHelpText(
        string fieldName, string helpId, string expectedErrorId)
    {
        ViewContext viewContext = CreateContext((fieldName, "Validation failed."));
        TagHelperOutput input = Output("input", ("type", "text"), ("aria-describedby", helpId));
        TagHelperOutput message = Output("span");

        new InvalidFieldTagHelper { For = For(fieldName), ViewContext = viewContext }.Process(TagContext(), input);
        new FieldErrorMessageTagHelper { For = For(fieldName), ViewContext = viewContext }.Process(TagContext(), message);

        Assert.Equal("true", Attribute(input, "aria-invalid"));
        Assert.Equal($"{helpId} {expectedErrorId}", Attribute(input, "aria-describedby"));
        Assert.Equal(expectedErrorId, Attribute(message, "id"));
    }

    [Fact]
    public void InvalidSelectAndTextarea_ReceiveAriaInvalidAndMatchingErrorId()
    {
        ViewContext viewContext = CreateContext(("Role", "Select a role."), ("Input.Description", "Too long."));
        TagHelperOutput select = Output("select");
        TagHelperOutput selectMessage = Output("span");
        TagHelperOutput textarea = Output("textarea");
        TagHelperOutput textareaMessage = Output("span");

        new InvalidFieldTagHelper { For = For("Role"), ViewContext = viewContext }.Process(TagContext(), select);
        new FieldErrorMessageTagHelper { For = For("Role"), ViewContext = viewContext }.Process(TagContext(), selectMessage);
        new InvalidFieldTagHelper { For = For("Input.Description"), ViewContext = viewContext }.Process(TagContext(), textarea);
        new FieldErrorMessageTagHelper { For = For("Input.Description"), ViewContext = viewContext }.Process(TagContext(), textareaMessage);

        Assert.Equal("true", Attribute(select, "aria-invalid"));
        Assert.Equal("Role-error", Attribute(select, "aria-describedby"));
        Assert.Equal("Role-error", Attribute(selectMessage, "id"));

        Assert.Equal("true", Attribute(textarea, "aria-invalid"));
        Assert.Equal("Input_Description-error", Attribute(textarea, "aria-describedby"));
        Assert.Equal("Input_Description-error", Attribute(textareaMessage, "id"));
    }
}
