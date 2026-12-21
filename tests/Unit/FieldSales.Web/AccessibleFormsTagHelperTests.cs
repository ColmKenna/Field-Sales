using FieldSales.AccessibleForms;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.Web.Tests;

/// <summary>The shared form tag helpers (FieldSales.AccessibleForms) that tie a control to its validation message and leave
/// out empty summaries (WCAG 2.2 SC 3.3.1, 4.1.2, 4.1.3).</summary>
[Trait("Category", "Unit")]
public sealed class AccessibleFormsTagHelperTests
{
    private static readonly EmptyModelMetadataProvider Metadata = new();

    private static ViewContext Context(string? invalidField = null, string prefix = "")
    {
        ModelStateDictionary state = new();
        if (invalidField is not null) state.AddModelError(invalidField, "Enter a name.");
        ViewContext context = new() { HttpContext = new DefaultHttpContext(), ViewData = new ViewDataDictionary(Metadata, state) };
        context.ViewData.TemplateInfo.HtmlFieldPrefix = prefix;
        return context;
    }

    private static ModelExpression For(string name) => new(name, Metadata.GetModelExplorerForType(typeof(string), null));

    private static TagHelperOutput Output(string tag, params (string Name, object Value)[] attributes) =>
        new(tag, new TagHelperAttributeList(attributes.Select(a => new TagHelperAttribute(a.Name, a.Value))),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

    private static TagHelperContext TagContext() => new([], new Dictionary<object, object>(), "id");

    private static string? Attribute(TagHelperOutput output, string name) =>
        output.Attributes.TryGetAttribute(name, out TagHelperAttribute? attribute) ? Text(attribute.Value) : null;

    private static string Text(object? value) => value is IHtmlContent html ? html.ToString()! : value?.ToString() ?? "";

    private static TagHelperOutput Field(ViewContext context, string name, params (string Name, object Value)[] attributes)
    {
        TagHelperOutput output = Output("input", attributes);
        new InvalidFieldTagHelper { For = For(name), ViewContext = context }.Process(TagContext(), output);
        return output;
    }

    [Fact]
    public void Should_MarkTheControlAndPointAtItsMessage_When_ItsFieldHasAnError()
    {
        TagHelperOutput output = Field(Context("Lines[0].Quantity"), "Lines[0].Quantity", ("type", "number"));

        Assert.Equal("true", Attribute(output, "aria-invalid"));
        Assert.Equal("Lines_0__Quantity-error", Attribute(output, "aria-describedby"));
    }

    [Fact]
    public void Should_KeepThePagesOwnDescriptionFirst_When_TheControlAlreadyHasHelpText()
    {
        TagHelperOutput output = Field(Context("Reason"), "Reason", ("type", "text"), ("aria-describedby", new HtmlString("reason-help")));

        Assert.Equal("reason-help Reason-error", Attribute(output, "aria-describedby"));
    }

    [Fact]
    public void Should_KeepThePagesOwnMessageLink_When_ThePageNamedItsMessage()
    {
        TagHelperOutput output = Field(Context("Input.Name"), "Input.Name", ("type", "text"), ("aria-describedby", "role-name-error"));

        Assert.Equal("true", Attribute(output, "aria-invalid"));
        Assert.Equal("role-name-error", Attribute(output, "aria-describedby"));
    }

    [Fact]
    public void Should_PreserveHintAndPageNamedError_When_BothExistInDescribedBy()
    {
        TagHelperOutput output = Field(Context("Input.Name"), "Input.Name", ("type", "text"), ("aria-describedby", "scope-name-help scope-name-error"));

        Assert.Equal("true", Attribute(output, "aria-invalid"));
        Assert.Equal("scope-name-help scope-name-error", Attribute(output, "aria-describedby"));
    }

    [Theory]
    [InlineData("select")]
    [InlineData("textarea")]
    public void Should_MarkSelectAndTextareaInvalid_When_TheirFieldHasAnError(string tag)
    {
        TagHelperOutput output = Output(tag);
        new InvalidFieldTagHelper { For = For("Input.Description"), ViewContext = Context("Input.Description") }.Process(TagContext(), output);

        Assert.Equal("true", Attribute(output, "aria-invalid"));
        Assert.Equal("Input_Description-error", Attribute(output, "aria-describedby"));
    }

    [Fact]
    public void Should_LeaveTheControlAsWritten_When_ItsFieldIsValidOrHidden()
    {
        TagHelperOutput valid = Field(Context("Other"), "Name", ("type", "text"), ("aria-describedby", "name-help"));
        TagHelperOutput hidden = Field(Context("Id"), "Id", ("type", "hidden"));

        Assert.Null(Attribute(valid, "aria-invalid"));
        Assert.Equal("name-help", Attribute(valid, "aria-describedby"));
        Assert.Null(Attribute(hidden, "aria-invalid"));
        Assert.Null(Attribute(hidden, "aria-describedby"));
    }

    [Fact]
    public void Should_UseTheFormPrefix_When_TheFieldSitsInsideAPrefixedTemplate()
    {
        TagHelperOutput output = Field(Context("Input.Name", prefix: "Input"), "Name", ("type", "text"));

        Assert.Equal("Input_Name-error", Attribute(output, "aria-describedby"));
    }

    [Fact]
    public void Should_GiveTheMessageTheIdTheControlPointsAt_When_ThePageNamedNone()
    {
        TagHelperOutput unnamed = Output("span");
        TagHelperOutput named = Output("span", ("id", "role-name-error"));
        new FieldErrorMessageTagHelper { For = For("Lines[0].Quantity"), ViewContext = Context() }.Process(TagContext(), unnamed);
        new FieldErrorMessageTagHelper { For = For("Input.Name"), ViewContext = Context() }.Process(TagContext(), named);

        Assert.Equal("Lines_0__Quantity-error", Attribute(unnamed, "id"));
        Assert.Equal("role-name-error", Attribute(named, "id"));
    }

    [Theory]
    [InlineData("validation-summary-valid", true)]
    [InlineData("geography-errors validation-summary-valid", true)]
    [InlineData("validation-summary-errors", false)]
    public void Should_LeaveOutTheSummary_When_ItHasNothingToSay(string classes, bool suppressed)
    {
        TagHelperOutput output = Output("div", ("class", new HtmlString(classes)), ("role", "alert"));
        new EmptyValidationSummaryTagHelper().Process(TagContext(), output);

        Assert.Equal(suppressed, output.TagName is null);
    }
}
