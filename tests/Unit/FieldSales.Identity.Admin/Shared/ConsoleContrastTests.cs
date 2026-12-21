using FieldSales.Tests.Accessibility;

namespace FieldSales.Identity.Admin.Tests.Shared;

/// <summary>WCAG 2.2 AA colour checks on the Identity console and sign-in pages, as their layouts load the stylesheets:
/// text at 4.5:1 (SC 1.4.3), control outlines and the focus ring at 3:1 (SC 1.4.11, 2.4.7).</summary>
[Trait("Category", "Unit")]
public class ConsoleContrastTests
{
    private const string Css = "src/FieldSales.Identity/src/FieldSales.Identity/wwwroot/css/";
    private static readonly Stylesheet Admin = Stylesheet.Load(Css + "shared.css", Css + "admin.css");
    private static readonly Stylesheet Public = Stylesheet.Load(Css + "shared.css", Css + "public.css");
    private const string White = "#ffffff";

    [Theory]
    [InlineData(".field-label")]
    [InlineData(".form-text")]
    [InlineData(".btn-tertiary")]
    [InlineData(".empty-state")]
    [InlineData(".crumbs .sep")]
    public void Should_ReadSecondaryAdminTextOnWhite_When_ItUsesTheDimTone(string selector) =>
        Contrast.AtLeast(Contrast.Text, Admin.Value(selector, "color"), White, selector);

    [Theory]
    [InlineData(".auth-brand-sub")]
    [InlineData(".auth-footer-text")]
    public void Should_ReadSecondarySignInTextOnWhite_When_ItUsesTheDimTone(string selector) =>
        Contrast.AtLeast(Contrast.Text, Public.Value(selector, "color"), White, selector);

    [Fact]
    public void Should_ReadEveryRulesOwnTextOnItsOwnBackground_When_ARuleSetsBoth()
    {
        // Disabled controls are exempt from SC 1.4.3; everything else a rule colours on its own background must read.
        var failures = Admin.ColourPairs().Concat(Public.ColourPairs())
            .Where(pair => !pair.Selector.Contains("disabled", StringComparison.Ordinal))
            .Select(pair => (pair.Selector, Ratio: Contrast.Ratio(pair.Colour, pair.Background), pair.Colour, pair.Background))
            .Where(pair => pair.Ratio < Contrast.Text)
            .Select(pair => $"{pair.Selector}: {pair.Colour} on {pair.Background} at {pair.Ratio:0.00}:1")
            .ToList();
        Assert.Empty(failures);
    }

    [Fact]
    public void Should_ReadTabHeadingsAndColumnHeadings_When_TheyUseTheDimToneOnTints()
    {
        Contrast.AtLeast(Contrast.Text, Admin.Token("--tab-text"), Admin.Token("--tab-hover-bg"), "ck-tabs heading while hovered");
        Contrast.AtLeast(Contrast.Text, Admin.Token("--tab-text"), Admin.Token("--tab-bg"), "ck-tabs heading");
        Contrast.AtLeast(Contrast.Text, Admin.Value(".responsive-table th", "color"), Admin.Value(".responsive-table th", "background"),
            "Table column heading");
    }

    [Fact]
    public void Should_ReadWhiteTextOnTheAccent_When_ButtonsAndMarksUseIt()
    {
        Contrast.AtLeast(Contrast.Text, White, Admin.Token("--accent"), "White on the accent (sign-in button, brand mark, avatar)");
        Contrast.AtLeast(Contrast.Text, Admin.Value(".brand-text .brand-sub", "color"), Admin.Token("--panel"), "Sidebar subtitle");
    }

    [Theory]
    [InlineData(".form-control")]
    [InlineData(".btn-secondary")]
    [InlineData(".pagination-btn")]
    [InlineData(".preset-card")]
    [InlineData(".scope-checkbox")]
    [InlineData(".btn-danger-outline")]
    public void Should_OutlineTheControlAtThreeToOne_When_ItSitsOnWhite(string selector) =>
        Contrast.AtLeast(Contrast.NonText, Admin.LineColour(selector, "border"), White, selector + " border");

    [Fact]
    public void Should_RingWhateverHasKeyboardFocus_When_ItSitsOnWhiteOrOnTheSidebar()
    {
        const string everything = ":where(a[href], button, input, select, textarea, summary, [tabindex]:not([tabindex=\"-1\"])):focus-visible";
        string ring = Admin.LineColour(everything, "outline");
        Assert.Equal(ring, Public.LineColour(everything, "outline"));
        Contrast.AtLeast(Contrast.NonText, ring, White, "Focus ring on white");
        Contrast.AtLeast(Contrast.NonText, ring, Admin.Token("--panel"), "Focus ring on the sidebar");
    }

    [Fact]
    public void Should_ReadSidebarSectionLabelsAndRingSidebarFocus_When_ItemsAreIdleHoveredOrActive()
    {
        Contrast.AtLeast(Contrast.Text, Admin.Value(".section-label", "color"), Admin.Token("--panel"), "Sidebar section label");

        const string sidebarFocus = ".sidebar :where(a[href], button, input, select, textarea, summary, [tabindex]:not([tabindex=\"-1\"])):focus-visible";
        string sidebarRing = Admin.LineColour(sidebarFocus, "outline");
        Contrast.AtLeast(Contrast.NonText, sidebarRing, Admin.Token("--panel"), "Sidebar focus ring on panel");
        Contrast.AtLeast(Contrast.NonText, sidebarRing, Admin.Token("--panel-hover"), "Sidebar focus ring on hover");
        Contrast.AtLeast(Contrast.NonText, sidebarRing, Admin.Token("--panel-active"), "Sidebar focus ring on active");
    }

    [Fact]
    public void Should_ReadMutedAndDangerText_When_PlacedOnTintedSurfaces()
    {
        string muted = Admin.Value(".preset-desc", "color");
        Contrast.AtLeast(Contrast.Text, muted, White, "Muted text on white");
        Contrast.AtLeast(Contrast.Text, muted, Admin.Value(".preset-card:hover", "background"), "Preset description on hovered card");
        Contrast.AtLeast(Contrast.Text, muted, Admin.Value(".preset-card.active", "background"), "Preset description on active card");

        string danger = Admin.Token("--danger");
        Contrast.AtLeast(Contrast.Text, danger, White, "Danger text on white");
        Contrast.AtLeast(Contrast.Text, danger, Admin.Token("--danger-soft"), "Danger text on soft danger surface");
        Contrast.AtLeast(Contrast.Text, Admin.Value(".dropdown .logout:hover", "color"), Admin.Value(".dropdown .logout:hover", "background"),
            "Logout dropdown item on hover");
    }

    [Theory]
    [InlineData(".form-control")]
    [InlineData(".btn-secondary")]
    [InlineData(".pagination-btn")]
    [InlineData(".preset-card")]
    [InlineData(".scope-checkbox")]
    [InlineData(".btn-danger-outline")]
    public void Should_OutlineTheControlAtThreeToOne_When_ItSitsOnLightTints(string selector)
    {
        string border = Admin.LineColour(selector, "border");
        Contrast.AtLeast(Contrast.NonText, border, "#f5f6f8", selector + " border on #f5f6f8");
        Contrast.AtLeast(Contrast.NonText, border, "#f8fafc", selector + " border on #f8fafc");
    }

    [Theory]
    [InlineData(".badge-success")]
    [InlineData(".badge-primary")]
    public void Should_OutlineStatusBadgesAtThreeToOne_When_DrawnOnTheirTint(string selector) =>
        Contrast.AtLeast(Contrast.NonText, Admin.LineColour(selector, "border"), Admin.Value(selector, "background"), selector + " border");
}
