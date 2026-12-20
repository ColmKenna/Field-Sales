using System.Globalization;
using System.Text.RegularExpressions;

namespace FieldSales.Tests.Accessibility;

/// <summary>
///     Reads a site's own stylesheet the way the WCAG contrast checks need it: the declarations of one exact selector,
///     with <c>var(--token)</c> resolved from <c>:root</c>. It only understands the plain rules these sites write, not
///     the cascade, so a check names the rule it relies on.
/// </summary>
internal sealed partial class Stylesheet
{
    private readonly string css;
    private readonly Dictionary<string, string> tokens;

    private Stylesheet(string css)
    {
        this.css = Comments().Replace(css, "");
        tokens = Declarations(":root").Where(pair => pair.Key.StartsWith("--", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

    /// <summary>Reads stylesheets from the repository root (the folder holding FieldSales.slnx), in the order a layout loads
    /// them, as one cascade.</summary>
    public static Stylesheet Load(params string[] relativePaths) =>
        new(string.Join("\n", relativePaths.Select(path => File.ReadAllText(Path.Combine(RepositoryRoot(), path)))));

    public static Stylesheet Parse(string css) => new(css);

    public static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FieldSales.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException($"No FieldSales.slnx above {AppContext.BaseDirectory}");
    }

    /// <summary>The value of a custom property, following <c>var()</c> references.</summary>
    public string Token(string name) =>
        tokens.TryGetValue(name, out string? value) ? Resolve(value) : throw new KeyNotFoundException($"No {name} in :root");

    /// <summary>The resolved value of <paramref name="property"/> in the rule whose selector list contains
    /// <paramref name="selector"/>. The last such rule wins, as it would in the browser.</summary>
    public string Value(string selector, string property) =>
        Find(selector, property) ?? throw new KeyNotFoundException($"No {property} for {selector}");

    /// <summary>The value of <paramref name="property"/> as written, <c>var()</c> references kept, for rules that must be
    /// tied to a token rather than to the number it holds today.</summary>
    public string Declared(string selector, string property) =>
        DeclaredAll(selector, property).LastOrDefault() ?? throw new KeyNotFoundException($"No {property} for {selector}");

    /// <summary>Every value of <paramref name="property"/> as written, in source order: the base rule first, then any
    /// <c>@media</c> overrides.</summary>
    public IReadOnlyList<string> DeclaredAll(string selector, string property) =>
        [.. Declarations(selector).Where(pair => pair.Key == property).Select(pair => pair.Value)];

    public string? Find(string selector, string property) =>
        Declarations(selector).LastOrDefault(pair => pair.Key == property).Value is { } value ? Resolve(value) : null;

    /// <summary>The colour a border or outline shorthand draws with (its last <c>#hex</c> or <c>var()</c> part).</summary>
    public string LineColour(string selector, string property)
    {
        string value = Value(selector, property);
        return HexColour().Matches(value) is { Count: > 0 } found ? found[^1].Value
            : throw new FormatException($"{selector} {property}: no colour in '{value}'");
    }

    /// <summary>Every rule that sets both an opaque hex text colour and a hex background, as the rule's own pair.</summary>
    public IEnumerable<(string Selector, string Colour, string Background)> ColourPairs()
    {
        foreach ((string selectors, string body) in Rules())
        {
            Dictionary<string, string> declared = [];
            foreach (string declaration in body.Split(';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon > 0) declared[declaration[..colon].Trim()] = Resolve(declaration[(colon + 1)..].Replace("!important", "").Trim());
            }
            string? colour = declared.GetValueOrDefault("color");
            string? background = declared.GetValueOrDefault("background-color") ?? declared.GetValueOrDefault("background");
            if (colour is null || background is null || !OpaqueHex().IsMatch(colour) || !OpaqueHex().IsMatch(background)) continue;
            yield return (Normalise(selectors), colour, background);
        }
    }

    public bool Has(string selector) => Rules().Any(rule => Selectors(rule.Selector).Contains(Normalise(selector)));

    private IEnumerable<KeyValuePair<string, string>> Declarations(string selector)
    {
        string wanted = Normalise(selector);
        foreach ((string selectors, string body) in Rules())
        {
            if (!Selectors(selectors).Contains(wanted)) continue;
            foreach (string declaration in body.Split(';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon > 0) yield return new(declaration[..colon].Trim(), declaration[(colon + 1)..].Replace("!important", "").Trim());
            }
        }
    }

    // Top-level and @media rules alike: a rule body never holds braces in these stylesheets.
    private IEnumerable<(string Selector, string Body)> Rules() =>
        Rule().Matches(css).Select(match => (match.Groups["selector"].Value, match.Groups["body"].Value));

    // Splits a selector list on its own commas, not those inside :where(), :not() or an attribute value.
    private static HashSet<string> Selectors(string list)
    {
        HashSet<string> selectors = new(StringComparer.Ordinal);
        int depth = 0, start = 0;
        for (int at = 0; at < list.Length; at++)
        {
            if (list[at] is '(' or '[') depth++;
            else if (list[at] is ')' or ']') depth--;
            else if (list[at] == ',' && depth == 0) { selectors.Add(Normalise(list[start..at])); start = at + 1; }
        }
        selectors.Add(Normalise(list[start..]));
        return selectors;
    }

    private static string Normalise(string selector) => Whitespace().Replace(selector.Trim(), " ");

    private string Resolve(string value) => Variable().Replace(value, match =>
        tokens.TryGetValue(match.Groups["name"].Value, out string? token) ? Resolve(token)
            : match.Groups["fallback"].Success ? Resolve(match.Groups["fallback"].Value) : match.Value);

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"(?<selector>[^{}@;]+)\{(?<body>[^{}]*)\}")] private static partial Regex Rule();
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex(@"var\(\s*(?<name>--[\w-]+)\s*(?:,\s*(?<fallback>[^()]+))?\)")] private static partial Regex Variable();
    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b")] private static partial Regex HexColour();
    [GeneratedRegex(@"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")] private static partial Regex OpaqueHex();
}

/// <summary>WCAG 2.2 contrast ratio between two opaque <c>#rgb</c> or <c>#rrggbb</c> colours.</summary>
internal static class Contrast
{
    public const double Text = 4.5, LargeText = 3.0, NonText = 3.0;

    public static double Ratio(string foreground, string background)
    {
        double a = Luminance(foreground), b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static void AtLeast(double minimum, string foreground, string background, string what)
    {
        double ratio = Ratio(foreground, background);
        Assert.True(ratio >= minimum, $"{what}: {foreground} on {background} is {ratio:0.00}:1, below {minimum}:1");
    }

    private static double Luminance(string colour)
    {
        string hex = colour.Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
        if (hex.Length != 6) throw new FormatException($"Not an opaque hex colour: '{colour}'");
        double Channel(int at)
        {
            double value = int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }
}
