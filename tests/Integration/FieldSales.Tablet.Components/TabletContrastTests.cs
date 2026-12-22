using FieldSales.Tests.Accessibility;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WCAG 2.2 SC 1.4.3 and 1.4.11 checks against the tablet's own stylesheet.</summary>
public sealed class TabletContrastTests
{
    private static readonly Stylesheet App = Stylesheet.Load("src/FieldSales.Tablet/wwwroot/app.css");

    [Fact]
    public void Should_ReadTheSignOutProblemOnItsOwnSurface_When_ItShowsInTheAppBar()
    {
        Contrast.AtLeast(Contrast.Text, App.Value(".app-bar .problem", "color"), App.Value(".app-bar .problem", "background"),
            "Sign-out problem in the app bar");
        Contrast.AtLeast(Contrast.NonText, App.Value(".app-bar .problem", "background"), App.Token("--brand"),
            "Sign-out problem's surface against the app bar");
    }

    [Fact]
    public void Should_MeasureTheAppBarsColoursAsTheBrowserWould_When_TheHelperReadsThem()
    {
        // The red text straight on the blue bar is what failed: the helper must see that pair as unreadable.
        Assert.True(Contrast.Ratio(App.Token("--alert"), App.Token("--brand")) < 1.1);
        Assert.Equal(21, Contrast.Ratio("#000", "#ffffff"), 2);
    }
}

/// <summary>How the tablet's native dialogs sit on screen (app.css).</summary>
public sealed class TabletDialogStyleTests
{
    private static readonly Stylesheet App = Stylesheet.Load("src/FieldSales.Tablet/wwwroot/app.css");

    [Fact]
    public void Should_HideAClosedDialog_When_ItsClassSetsADisplay()
    {
        Assert.Equal("flex", App.Value(".quantity-popover", "display"));
        Assert.Equal("none", App.Value(".tablet-dialog:not([open])", "display"));
    }

    [Fact]
    public void Should_KeepTheOrderScreensSheetsAtTheBottom_When_TheyOpenAsModalDialogs()
    {
        // A modal dialog is pinned top and bottom by the browser; the sheets let go of the top.
        Assert.Equal("auto", App.Value(".tablet-dialog.quantity-popover", "top"));
        Assert.Equal("auto", App.Value(".tablet-dialog.price-sheet", "top"));
        Assert.Equal("16px", App.Value(".tablet-dialog.price-sheet", "bottom"));
    }
}

/// <summary>The tablet's focus ring (WCAG 2.2 SC 2.4.7, 1.4.11; technique C40).</summary>
public sealed class TabletFocusRingTests
{
    private const string Path = "src/FieldSales.Tablet/wwwroot/app.css";
    private static readonly Stylesheet App = Stylesheet.Load(Path);

    [Fact]
    public void Should_RingEveryFocusableControl_When_ItTakesKeyboardFocus()
    {
        Assert.StartsWith("3px solid", App.Value(FocusRing.Everything, "outline"));
        Assert.Equal("0 0 0 2px " + App.Token("--focus-halo"), App.Value(FocusRing.Everything, "box-shadow"));
        Assert.Equal(1, FocusRing.Outlines(Path));
    }

    [Fact]
    public void Should_ShowTheRingOnEverySurface_When_ItIsTwoColours()
    {
        string ring = App.LineColour(FocusRing.Everything, "outline"), halo = App.Token("--focus-halo");
        Assert.True(Contrast.Ratio(ring, halo) >= FocusRing.TwoColourSeparation);
        Contrast.AtLeast(Contrast.NonText, ring, App.Token("--page"), "Ring on the page");
        Contrast.AtLeast(Contrast.NonText, ring, App.Token("--surface"), "Ring on a panel");
        Contrast.AtLeast(Contrast.NonText, ring, App.Value(".ready-notice", "background"), "Ring on a ready notice");
        Contrast.AtLeast(Contrast.NonText, ring, App.Value("#blazor-error-ui", "background"), "Ring on the error bar");
        Contrast.AtLeast(Contrast.NonText, halo, App.Token("--brand"), "Halo on the app bar");
    }
}

/// <summary>The tablet's skip link (WCAG 2.2 SC 2.4.1) and the room kept above its fixed order footer, so a focused
/// control is never hidden behind it (SC 2.4.11).</summary>
public sealed class TabletFocusClearanceTests
{
    private static readonly Stylesheet App = Stylesheet.Load("src/FieldSales.Tablet/wwwroot/app.css");

    [Theory]
    [InlineData(".new-order")]
    [InlineData(".record-call")]
    [InlineData(".saved-call")]
    public void Should_ReserveTheFootersHeightAtTheEnd_When_APageShowsTheOrderFooter(string page) =>
        Assert.Equal(["var(--footer-clearance)", "var(--footer-clearance-wrapped)"], App.DeclaredAll(page, "padding-bottom"));

    [Fact]
    public void Should_StopScrollingAboveTheFooter_When_FocusMovesToAControl()
    {
        Assert.Equal("fixed", App.Value(".order-footer", "position"));
        Assert.Equal(["calc(var(--footer-clearance) + 16px)", "calc(var(--footer-clearance-wrapped) + 16px)"],
            App.DeclaredAll("html:has(.order-footer)", "scroll-padding-bottom"));
        Assert.True(int.Parse(App.Token("--footer-clearance-wrapped").TrimEnd('p', 'x')) > int.Parse(App.Token("--footer-clearance").TrimEnd('p', 'x')));
    }

    [Fact]
    public void Should_ShowTheSkipLinkOnlyWhileFocused_When_ItIsReadable()
    {
        Assert.StartsWith("-", App.Value(".skip-link", "top"));
        Assert.Equal("8px", App.Value(".skip-link:focus", "top"));
        Contrast.AtLeast(Contrast.Text, App.Value(".skip-link", "color"), App.Value(".skip-link", "background"), "Skip link");
    }
}

/// <summary>Location search rows scale and wrap cleanly at 200% text resize (WCAG 2.2 SC 1.4.4, Failure F69, G142, C28).</summary>
public sealed class TabletLocationSearchStyleTests
{
    private static readonly Stylesheet App = Stylesheet.Load("src/FieldSales.Tablet/wwwroot/app.css");

    [Fact]
    public void Should_RenderSearchResultsAsUnstyledListWithFluidTouchTargetRows_When_Resized()
    {
        Assert.Equal("none", App.Value(".search-results", "list-style"));
        Assert.Equal("0", App.Value(".search-results", "padding"));

        string? height = App.Find(".shop-result", "height");
        Assert.True(height is null || height == "auto", $".shop-result must not set a fixed height, found '{height}'");

        string minHeight = App.Value(".shop-result", "min-height");
        double rootPx = double.Parse(App.Value("html", "font-size").TrimEnd('p', 'x'), System.Globalization.CultureInfo.InvariantCulture);
        double minHeightPx = minHeight.EndsWith("rem", StringComparison.Ordinal)
            ? double.Parse(minHeight[..^3], System.Globalization.CultureInfo.InvariantCulture) * rootPx
            : minHeight.EndsWith("px", StringComparison.Ordinal)
                ? double.Parse(minHeight[..^2], System.Globalization.CultureInfo.InvariantCulture)
                : throw new FormatException($"Unexpected min-height unit '{minHeight}'");
        Assert.True(minHeightPx >= 80, $".shop-result min-height '{minHeight}' ({minHeightPx}px) must be at least 80px");
    }

    [Theory]
    [InlineData(".shop-result strong")]
    [InlineData(".shop-result span")]
    public void Should_WrapShopResultTextWithoutClipping_When_NamesAreLongOrZoomed(string selector)
    {
        Assert.NotEqual("nowrap", App.Find(selector, "white-space"));
        Assert.NotEqual("hidden", App.Find(selector, "overflow"));
        Assert.NotEqual("ellipsis", App.Find(selector, "text-overflow"));
        Assert.Equal("anywhere", App.Value(selector, "overflow-wrap"));
    }
}
