using System.Text.RegularExpressions;

namespace FieldSales.Tests.Accessibility;

/// <summary>The one focus ring a stylesheet gives everything a keyboard can reach (WCAG 2.2 SC 2.4.7, 1.4.11).</summary>
internal static partial class FocusRing
{
    public const string Everything = ":where(a[href], button, input, select, textarea, summary, [tabindex]:not([tabindex=\"-1\"])):focus-visible";

    /// <summary>Technique C40: two colours at least 9:1 apart, so one of them is at 3:1 against any background.</summary>
    public const double TwoColourSeparation = 9.0;

    /// <summary>How many outline declarations the stylesheet's own text makes, so a control can't quietly set its own ring.</summary>
    public static int Outlines(string relativePath) =>
        OutlineDeclaration().Matches(File.ReadAllText(Path.Combine(Stylesheet.RepositoryRoot(), relativePath))).Count;

    [GeneratedRegex(@"(?<![\w-])outline\s*:")] private static partial Regex OutlineDeclaration();
}
