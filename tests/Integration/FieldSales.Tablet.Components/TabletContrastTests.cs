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
