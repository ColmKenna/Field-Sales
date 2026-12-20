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
