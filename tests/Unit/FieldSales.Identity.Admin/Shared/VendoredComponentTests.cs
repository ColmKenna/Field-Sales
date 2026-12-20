using System.Text.RegularExpressions;
using FieldSales.Tests.Accessibility;

namespace FieldSales.Identity.Admin.Tests.Shared;

/// <summary>The patched ck-tabs and ck-responsive-table in the console (VENDORED-PATCHES.md): tab states readable in the
/// console's theme (SC 1.4.3, 2.4.7), and every table, tab list and row action named for what it holds or does
/// (SC 1.3.1, 2.4.6, 2.5.3).</summary>
[Trait("Category", "Unit")]
public sealed partial class VendoredComponentTests
{
    private const string Project = "src/FieldSales.Identity/src/FieldSales.Identity/";
    private static readonly string Root = Stylesheet.RepositoryRoot();

    // The component's shadow stylesheet, themed by the custom properties shared.css sets on :root.
    private static readonly Stylesheet Tabs = Stylesheet.Parse(
        File.ReadAllText(Path.Combine(Root, Project, "wwwroot/css/shared.css")) +
        ShadowCss(File.ReadAllText(Path.Combine(Root, Project, "wwwroot/lib/ck-tabs-webcomponent/index.esm.js"))));

    private static string ShadowCss(string bundle)
    {
        int start = bundle.IndexOf("const cssText = `", StringComparison.Ordinal) + "const cssText = `".Length;
        return bundle[start..bundle.IndexOf('`', start)];
    }

    [Theory]
    [InlineData(".tab-heading", "a tab")]
    [InlineData(".tab-heading:hover", "a hovered tab")]
    [InlineData(".tab-heading:active", "a pressed tab")]
    [InlineData(".tab-heading.active", "the chosen tab")]
    public void Should_ReadTheTabLabel_When_TheTabIsInAnyState(string selector, string what)
    {
        string background = Tabs.Value(selector, "background");
        string text = Tabs.Find(selector, "color") ?? Tabs.Value(".tab-heading", "color");
        Contrast.AtLeast(Contrast.Text, text, background, what);
    }

    [Fact]
    public void Should_RingAFocusedTabAtThreeToOne_When_ItSitsOnTheTabBackground() =>
        Contrast.AtLeast(Contrast.NonText, Tabs.LineColour(".tab-heading:focus-visible", "outline"), Tabs.Value(".tab-heading", "background"), "Tab focus ring");

    public static TheoryData<string> AdminPages()
    {
        TheoryData<string> pages = [];
        string admin = Path.Combine(Root, Project, "Pages", "Admin");
        foreach (string page in System.IO.Directory.EnumerateFiles(admin, "*.cshtml", SearchOption.AllDirectories))
            pages.Add(Path.GetRelativePath(admin, page).Replace('\\', '/'));
        return pages;
    }

    private static string Page(string page) => File.ReadAllText(Path.Combine(Root, Project, "Pages", "Admin", page));

    [Theory]
    [MemberData(nameof(AdminPages))]
    public void Should_NameEveryTableAndTabList_When_APageShowsOne(string page)
    {
        foreach (Match host in OpeningTag().Matches(Page(page)))
            Assert.True(host.Value.Contains("aria-label=\"", StringComparison.Ordinal), $"{page}: {host.Value} needs an aria-label");
    }

    [Theory]
    [MemberData(nameof(AdminPages))]
    public void Should_NameTheRowInEachRowAction_When_ATableHasAnActionsColumn(string page)
    {
        foreach (Match cell in ActionsCell().Matches(Page(page)))
        foreach (Match action in Action().Matches(cell.Value))
        {
            Match label = AriaLabel().Match(action.Groups["tag"].Value);
            Assert.True(label.Success, $"{page}: {action.Groups["tag"].Value} needs an aria-label naming its row");
            string visible = Regex.Replace(action.Groups["text"].Value, @"<[^>]+>|&rarr;|→", "").Trim();
            Assert.StartsWith(visible + " ", label.Groups["label"].Value);
        }
    }

    [GeneratedRegex("<ck-(?:responsive-table|tabs)\\b[^>]*>")] private static partial Regex OpeningTag();
    [GeneratedRegex("<ck-responsive-col class=\"actions-cell\">.*?</ck-responsive-col>", RegexOptions.Singleline)] private static partial Regex ActionsCell();
    [GeneratedRegex("(?<tag><(?:a|button)\\b[^>]*>)(?<text>.*?)</(?:a|button)>", RegexOptions.Singleline)] private static partial Regex Action();
    [GeneratedRegex("aria-label=\"(?<label>[^\"]+)\"")] private static partial Regex AriaLabel();
}
