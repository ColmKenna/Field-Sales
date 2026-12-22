using System.Text.Encodings.Web;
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

    private static string Render(TagHelperOutput output)
    {
        using StringWriter writer = new();
        output.WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    private static async Task<string> RenderFormAsync(ViewContext context, Func<string> renderChildren)
    {
        TagHelperOutput formOutput = new(
            "form",
            new TagHelperAttributeList(),
            (_, _) =>
            {
                DefaultTagHelperContent content = new();
                content.SetHtmlContent(renderChildren());
                return Task.FromResult<TagHelperContent>(content);
            });
        await new AccessibleFormTagHelper { ViewContext = context }.ProcessAsync(TagContext(), formOutput);
        return formOutput.IsContentModified
            ? formOutput.Content.GetContent()
            : (await formOutput.GetChildContentAsync()).GetContent();
    }

    [Fact]
    public async Task Should_RemoveDanglingDescribedBy_When_FormOmitsValidationSpan()
    {
        ViewContext context = Context("Reason");

        string html = await RenderFormAsync(context, () =>
        {
            TagHelperOutput withoutHint = Field(context, "Reason", ("type", "text"));
            TagHelperOutput withHint = Field(context, "Reason", ("type", "text"), ("aria-describedby", new HtmlString("reason-help")));
            return Render(withoutHint) + Render(withHint);
        });

        Assert.Contains("aria-invalid=\"true\"", html);
        Assert.DoesNotContain("Reason-error", html);
        Assert.Contains("aria-describedby=\"reason-help\"", html);
    }

    [Fact]
    public async Task Should_KeepDescribedBy_When_FormRendersMatchingValidationSpan()
    {
        ViewContext context = Context("TargetKey");

        string html = await RenderFormAsync(context, () =>
        {
            TagHelperOutput control = Field(context, "TargetKey", ("type", "text"));
            TagHelperOutput span = Output("span");
            new FieldErrorMessageTagHelper { For = For("TargetKey"), ViewContext = context }.Process(TagContext(), span);
            return Render(control) + Render(span);
        });

        Assert.Contains("aria-invalid=\"true\"", html);
        Assert.Contains("aria-describedby=\"TargetKey-error\"", html);
        Assert.Contains("id=\"TargetKey-error\"", html);
    }

    [Fact]
    public async Task Should_KeepDescribedBy_When_FormContainsManualErrorSpanId()
    {
        ViewContext context = Context("Name");

        string html = await RenderFormAsync(context, () =>
        {
            TagHelperOutput control = Field(context, "Name", ("type", "text"));
            return Render(control) + "<span id=\"Name-error\" class=\"field-validation-error\">Enter a name.</span>";
        });

        Assert.Contains("aria-invalid=\"true\"", html);
        Assert.Contains("aria-describedby=\"Name-error\"", html);
    }

    [Fact]
    public async Task Should_IsolateValidationSpanIdsPerForm_When_SiblingFormsRenderOnSamePage()
    {
        ViewContext context = Context("Name");

        string firstForm = await RenderFormAsync(context, () =>
        {
            TagHelperOutput control = Field(context, "Name", ("type", "text"));
            TagHelperOutput span = Output("span");
            new FieldErrorMessageTagHelper { For = For("Name"), ViewContext = context }.Process(TagContext(), span);
            return Render(control) + Render(span);
        });

        string secondForm = await RenderFormAsync(context, () =>
        {
            TagHelperOutput control = Field(context, "Name", ("type", "text"));
            return Render(control);
        });

        Assert.Contains("aria-describedby=\"Name-error\"", firstForm);
        Assert.Contains("aria-invalid=\"true\"", secondForm);
        Assert.DoesNotContain("aria-describedby", secondForm);
    }

    [Theory]
    [InlineData("input")]
    [InlineData("select")]
    [InlineData("textarea")]
    [InlineData("fieldset")]
    public async Task Should_BindManualFieldAndRenderInlineError_When_UsingErrorFor(string tag)
    {
        ViewContext context = Context("State");

        string html = await RenderFormAsync(context, () =>
        {
            TagHelperOutput control = Output(tag, ("name", "State"));
            new InvalidFieldTagHelper { ErrorFor = "State", ViewContext = context }.Process(TagContext(), control);

            TagHelperOutput span = Output("span");
            new FieldErrorMessageTagHelper { ErrorFor = "State", ViewContext = context }.Process(TagContext(), span);
            return Render(control) + Render(span);
        });

        Assert.Contains("aria-invalid=\"true\"", html);
        Assert.Contains("aria-describedby=\"State-error\"", html);
        Assert.Contains("id=\"State-error\"", html);
        Assert.Contains("field-validation-error", html);
        Assert.Contains("Enter a name.", html);
    }

    [Fact]
    public async Task Should_ScopeManualErrorsToActiveRow_When_ErrorActiveIsFalseOnSiblingRows()
    {
        ViewContext context = Context("Reason");

        string inactiveRow = await RenderFormAsync(context, () =>
        {
            TagHelperOutput control = Output("input", ("id", "reason-1"), ("name", "Reason"));
            new InvalidFieldTagHelper { ErrorFor = "Reason", ErrorActive = false, ErrorId = "reason-1-error", ViewContext = context }.Process(TagContext(), control);

            TagHelperOutput span = Output("span", ("id", "reason-1-error"));
            new FieldErrorMessageTagHelper { ErrorFor = "Reason", ErrorActive = false, ViewContext = context }.Process(TagContext(), span);
            return Render(control) + Render(span);
        });

        string activeRow = await RenderFormAsync(context, () =>
        {
            TagHelperOutput control = Output("input", ("id", "reason-2"), ("name", "Reason"));
            new InvalidFieldTagHelper { ErrorFor = "Reason", ErrorActive = true, ErrorId = "reason-2-error", ViewContext = context }.Process(TagContext(), control);

            TagHelperOutput span = Output("span", ("id", "reason-2-error"));
            new FieldErrorMessageTagHelper { ErrorFor = "Reason", ErrorActive = true, ViewContext = context }.Process(TagContext(), span);
            return Render(control) + Render(span);
        });

        Assert.DoesNotContain("aria-invalid", inactiveRow);
        Assert.DoesNotContain("aria-describedby", inactiveRow);
        Assert.DoesNotContain("reason-1-error", inactiveRow);

        Assert.Contains("aria-invalid=\"true\"", activeRow);
        Assert.Contains("aria-describedby=\"reason-2-error\"", activeRow);
        Assert.Contains("id=\"reason-2-error\"", activeRow);
        Assert.Contains("Enter a name.", activeRow);
    }

    [Fact]
    public void Should_LeaveValidAndHiddenManualControlsUnchanged_AndSuppressValidManualErrorSpan()
    {
        ViewContext context = Context("Other");

        TagHelperOutput valid = Output("input", ("type", "text"), ("name", "Name"), ("aria-describedby", "name-help"));
        new InvalidFieldTagHelper { ErrorFor = "Name", ViewContext = context }.Process(TagContext(), valid);

        TagHelperOutput hidden = Output("input", ("type", "hidden"), ("name", "Other"));
        new InvalidFieldTagHelper { ErrorFor = "Other", ViewContext = context }.Process(TagContext(), hidden);

        TagHelperOutput validSpan = Output("span");
        new FieldErrorMessageTagHelper { ErrorFor = "Name", ViewContext = context }.Process(TagContext(), validSpan);

        TagHelperOutput inactiveBoundSpan = Output("span");
        new FieldErrorMessageTagHelper { For = For("Other"), ErrorActive = false, ViewContext = Context("Other") }.Process(TagContext(), inactiveBoundSpan);

        Assert.Null(Attribute(valid, "aria-invalid"));
        Assert.Equal("name-help", Attribute(valid, "aria-describedby"));
        Assert.Null(Attribute(hidden, "aria-invalid"));
        Assert.Null(Attribute(hidden, "aria-describedby"));
        Assert.Null(validSpan.TagName);
        Assert.Null(inactiveBoundSpan.TagName);
    }
}
