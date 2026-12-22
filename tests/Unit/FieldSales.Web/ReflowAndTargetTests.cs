using System.Text.RegularExpressions;
using FieldSales.Tests.Accessibility;
using FieldSales.Web.Presentation;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FieldSales.Web.Tests;

/// <summary>WCAG 2.2 reflow, keyboard, target-size and labelling rules for the staff website's pages and stylesheet
/// (SC 1.4.10, 2.1.1, 2.5.8, 3.3.2, 4.1.1).</summary>
[Trait("Category", "Unit")]
public sealed partial class ReflowAndTargetTests
{
    private static readonly Stylesheet Site = Stylesheet.Load("src/FieldSales.Web/wwwroot/css/site.css");

    public static TheoryData<string> Pages()
    {
        TheoryData<string> pages = [];
        string root = Path.Combine(Stylesheet.RepositoryRoot(), "src", "FieldSales.Web", "Pages");
        foreach (string page in System.IO.Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories))
            pages.Add(Path.GetRelativePath(root, page));
        return pages;
    }

    private static string[] Lines(string page) =>
        File.ReadAllLines(Path.Combine(Stylesheet.RepositoryRoot(), "src", "FieldSales.Web", "Pages", page));

    [Theory]
    [MemberData(nameof(Pages))]
    public void Should_HoldEveryTableInAScrollRegion_When_APageRendersOne(string page)
    {
        string[] lines = Lines(page);
        for (int at = 0; at < lines.Length; at++)
        {
            if (!TableStart().IsMatch(lines[at])) continue;
            string opener = lines.Take(at).LastOrDefault(line => line.Trim().Length > 0) ?? "";
            Assert.True(opener.Contains("scroll-region=\"", StringComparison.Ordinal),
                $"{page}:{at + 1}: a <table> must sit directly inside <div scroll-region=\"...\">");
        }
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void Should_GiveEachRadioItsOwnId_When_SeveralShareAModelProperty(string page)
    {
        // asp-for gives every radio of a property the same id unless the markup names one.
        foreach ((string line, int at) in Lines(page).Select((line, at) => (line, at)))
        {
            foreach (Match radio in Radio().Matches(line))
                Assert.True(radio.Value.Contains(" id=\"", StringComparison.Ordinal), $"{page}:{at + 1}: {radio.Value}");
        }
    }

    [Fact]
    public void Should_RenderANamedFocusableRegion_When_ADivAsksForOne()
    {
        TagHelperOutput output = Render(new ScrollRegionTagHelper { Label = "Orders" }, ("class", "directory-table"));

        Assert.Equal("directory-table table-scroll", output.Attributes["class"].Value.ToString());
        Assert.Equal("region", output.Attributes["role"].Value);
        Assert.Equal("0", output.Attributes["tabindex"].Value);
        Assert.Equal("Orders", output.Attributes["aria-label"].Value);
    }

    [Fact]
    public void Should_RefuseARegionWithoutAName_When_TheLabelIsBlank() =>
        Assert.Throws<InvalidOperationException>(() => Render(new ScrollRegionTagHelper { Label = " " }));

    [Fact]
    public void Should_ScrollWideTablesAndShowFocus_When_TheRegionIsStyled()
    {
        Assert.Equal("auto", Site.Value(".table-scroll", "overflow-x"));
        Assert.Equal("relative", Site.Value(".table-scroll", "position"));
        // The region's tabindex="0" brings it under the one focus ring everything focusable shares.
        Assert.StartsWith("3px solid", Site.Value(FocusRing.Everything, "outline"));
        Assert.Contains("[tabindex]", FocusRing.Everything, StringComparison.Ordinal);
    }

    [Fact]
    public void Should_HideTextOnlyFromSight_When_ItIsVisuallyHidden()
    {
        Assert.Equal("absolute", Site.Value(".visually-hidden", "position"));
        Assert.Equal("1px", Site.Value(".visually-hidden", "width"));
        Assert.Equal("rect(0 0 0 0)", Site.Value(".visually-hidden", "clip"));
    }

    [Theory]
    [InlineData(".product-form .brand-choice input", "width")]
    [InlineData(".product-form .brand-choice input", "height")]
    [InlineData(".product-form .brand-choice input", "min-height")]
    [InlineData(".pagination a", "min-width")]
    [InlineData(".pagination a", "min-height")]
    [InlineData(".coverage-navigation a", "min-width")]
    [InlineData(".coverage-navigation a", "min-height")]
    public void Should_MakeSmallTargetsAtLeast24Pixels_When_TheyAreTappedOrClicked(string selector, string property) =>
        Assert.True(Pixels(Site.Value(selector, property)) >= 24, $"{selector} {property} is {Site.Value(selector, property)}");

    [Theory]
    [InlineData(".pagination a")]
    [InlineData(".coverage-navigation a")]
    public void Should_RenderAdjacentNavigationTargetsAsInlineFlex_When_StyledForTouchTargets(string selector) =>
        Assert.Equal("inline-flex", Site.Value(selector, "display"));

    [Fact]
    public void Should_WrapProductHeadingAndAvailabilityState_When_ViewportIsNarrow()
    {
        Assert.Equal("wrap", Site.Value(".product-heading", "flex-wrap"));
        Assert.Equal("anywhere", Site.Value(".product-heading", "overflow-wrap"));
        Assert.Equal("100%", Site.Value(".availability-state", "max-width"));
        Assert.Equal(["nowrap", "normal"], Site.DeclaredAll(".availability-state", "white-space"));
    }

    [Fact]
    public void Should_ReflowOrderTotalsIntoFlexibleAndStackedTracks_When_ViewportIsNarrow()
    {
        Assert.Equal(["minmax(0, auto) minmax(0, auto)", "minmax(0, 1fr)"], Site.DeclaredAll(".order-totals", "grid-template-columns"));
        Assert.Equal("anywhere", Site.Value(".order-totals", "overflow-wrap"));
        Assert.Equal(["end", "start"], Site.DeclaredAll(".order-totals dd", "text-align"));
    }

    [Fact]
    public void Should_PreventProductFormFieldsetsFromOverflowing_When_ViewportIsNarrow()
    {
        Assert.Equal("0", Site.Value(".product-form fieldset", "min-width"));
        Assert.Equal("100%", Site.Value(".product-form fieldset legend", "max-width"));
    }

    private static double Pixels(string value) =>
        value.EndsWith("rem", StringComparison.Ordinal) ? double.Parse(value[..^3], System.Globalization.CultureInfo.InvariantCulture) * 16
        : double.Parse(value.Replace("px", ""), System.Globalization.CultureInfo.InvariantCulture);

    private static TagHelperOutput Render(TagHelper helper, params (string Name, string Value)[] attributes)
    {
        TagHelperAttributeList list = [.. attributes.Select(attribute => new TagHelperAttribute(attribute.Name, attribute.Value))];
        TagHelperContext context = new("div", list, new Dictionary<object, object>(), Guid.NewGuid().ToString("N"));
        TagHelperOutput output = new("div", list, (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        helper.Process(context, output);
        return output;
    }

    [GeneratedRegex(@"<table\b")] private static partial Regex TableStart();
    [GeneratedRegex(@"<input[^>]*type=""radio""[^>]*asp-for=[^>]*>")] private static partial Regex Radio();
}
