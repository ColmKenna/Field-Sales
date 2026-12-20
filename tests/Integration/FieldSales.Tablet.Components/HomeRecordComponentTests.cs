using System.Net;
using System.Text.RegularExpressions;
using FieldSales.Tablet.Components.Shared;
using FieldSales.Tablet.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FieldSales.Tablet.Components.Tests;

[Trait("Category", "Integration")]
public sealed class HomeRecordComponentTests
{
    private static readonly HomeLocation Murphys = new(Guid.Parse("48000000-0000-0000-0000-000000000001"), "Murphy's Pharmacy", "Rathdrum", "Murphy's");
    private static readonly HomeLocation Nolans = new(Guid.Parse("48000000-0000-0000-0000-000000000002"), "Nolan's Pharmacy", "Rathdrum", "Nolan's");
    private static readonly DateTimeOffset At = new(2026, 9, 22, 9, 40, 0, TimeSpan.Zero);

    [Fact]
    public async Task Should_RenderTheS2RecordWithNamedStatesAndShopLinks_When_TheDayHasBeenCaptured()
    {
        string html = await Render(S2());
        Assert.Contains("Murphy's Pharmacy", html);
        Assert.Contains("Done", html);
        Assert.Contains("Call 09:40", html);
        Assert.Contains("Ready to Send", html);
        Assert.Contains("Nolan's Pharmacy", html);
        Assert.Contains("Unplanned", html);
        Assert.Contains("Saved 11:15", html);
        Assert.Contains($"/locations/{Murphys.Id}", html);
        Assert.Contains($"/locations/{Nolans.Id}", html);
        Assert.Contains("Unsent: 3", html);
        Assert.True(html.IndexOf("Murphy's", StringComparison.Ordinal) < html.IndexOf("Nolan's", StringComparison.Ordinal));
    }

    [Fact] // WCAG 2.2 SC 1.3.1: a town's heading introduces its own list; a list holds only its rows.
    public async Task Should_PutEachTownsHeadingBeforeItsOwnList_When_ShopsAreInSeveralTowns()
    {
        HomeLocation wicklow = new(Guid.NewGuid(), "Quinn's Centra", "Wicklow", "Quinn's");
        HomeDayRecord record = new(new(2026, 9, 22), [], [new("today", "Today",
            [new(Murphys, false, [], []), new(Nolans, false, [], []), new(wicklow, false, [], [])], "No visits scheduled today")]);

        string html = await Render(record);

        Assert.Equal(2, Regex.Matches(html, "role=\"list\"").Count);
        Assert.Matches("<h3 class=\"home-town\">Rathdrum</h3>\\s*<div class=\"home-record-rows\" role=\"list\">", html);
        Assert.Matches("<h3 class=\"home-town\">Wicklow</h3>\\s*<div class=\"home-record-rows\" role=\"list\">", html);
        foreach (Match list in Regex.Matches(html, "role=\"list\">(?<rows>.*?)</a>\\s*</div>\\s*</div>", RegexOptions.Singleline))
            Assert.DoesNotContain("<h3", list.Groups["rows"].Value);
    }

    [Fact]
    public async Task Should_KeepTheEmptyPlanAndUnplannedActivity_When_ProductionHasNoVisitSource()
    {
        HomeDayRecord s2 = S2();
        var production = s2 with { Sections = [s2.Sections[0] with { Locations = [] },
            s2.Sections[1] with { Locations = [s2.Sections[0].Locations[0] with { IsPlanned = false }, .. s2.Sections[1].Locations] }] };
        string html = await Render(production);
        Assert.Contains("No visits scheduled today", html);
        Assert.Contains("Murphy's Pharmacy", html);
        Assert.Contains("Nolan's Pharmacy", html);
    }

    [Fact]
    public async Task Should_AppendACounterAndSectionWithoutChangingExistingContent_When_ExtensionsAreSupplied()
    {
        HomeDayRecord original = S2();
        var extended = original with
        {
            Counters = [.. original.Counters, new("fixture", "Fixture counter", 2, "/fixture")],
            Sections = [.. original.Sections, new("fixture", "Fixture section", [], "Additional section content")]
        };
        string html = await Render(extended);
        Assert.Contains("Fixture counter: 2", html);
        Assert.Contains("Fixture section", html);
        Assert.Contains("Additional section content", html);
        Assert.Contains("Unsent: 3", html);
        Assert.Contains("Murphy's Pharmacy", html);
        Assert.Contains("Saved 11:15", html);
        Assert.True(html.IndexOf("Unplanned today", StringComparison.Ordinal) < html.IndexOf("Fixture section", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_RenderAnIndependentSection_When_AFeatureSuppliesItsOwnContent()
    {
        RenderFragment extra = builder =>
        {
            builder.OpenElement(0, "section");
            builder.AddAttribute(1, "aria-label", "Example independent section");
            builder.OpenElement(2, "h2");
            builder.AddContent(3, "Example request section");
            builder.CloseElement();
            builder.OpenElement(4, "a");
            builder.AddAttribute(5, "href", "/fixture-request");
            builder.AddContent(6, "Example request action");
            builder.CloseElement();
            builder.CloseElement();
        };
        string html = await Render(S2(), extra);
        Assert.Contains("Example request section", html);
        Assert.Contains("href=\"/fixture-request\"", html);
        Assert.Contains("Example request action", html);
        Assert.Contains("Murphy's Pharmacy", html);
        Assert.Contains("Saved 11:15", html);
        Assert.True(html.IndexOf("Unplanned today", StringComparison.Ordinal) < html.IndexOf("Example request section", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_ShowZeroAsTextInsteadOfAnActiveException_When_ThereIsNothingUnsent()
    {
        var empty = S2() with { Counters = [new("unsent", "Unsent", 0, "/sync")], Sections = [] };
        string html = await Render(empty);
        Assert.Contains("Unsent: 0", html);
        Assert.DoesNotContain("href=\"/sync\"", html);
    }

    [Fact] // WI-081 C2: the strip as it is before the "not supplied" counter
    public async Task Should_ShowZeroWithoutALinkAndNonZeroAsALink_When_TheStripRenders()
    {
        var waiting = S2() with { Counters = [new("unsent", "Unsent", 3, "/sync", "1 needs attention")], Sections = [] };
        var nothing = S2() with { Counters = [new("unsent", "Unsent", 0, "/sync")], Sections = [] };

        string active = Strip(await Render(waiting));
        string quiet = Strip(await Render(nothing));

        Assert.Equal("<a href=\"/sync\">Unsent: 3<span> · 1 needs attention</span></a>", active);
        Assert.Equal("<span class=\"home-counter-zero\">Unsent: 0</span>", quiet);
    }

    /// <summary>What the exception strip holds, without the whitespace between its counters.</summary>
    private static string Strip(string html)
    {
        const string Open = "<nav class=\"home-exceptions\" aria-label=\"Day exceptions\">";
        int start = html.IndexOf(Open, StringComparison.Ordinal) + Open.Length;
        return html[start..html.IndexOf("</nav>", start, StringComparison.Ordinal)].Trim();
    }

    private static HomeDayRecord S2() => new(new(2026, 9, 22), [new("unsent", "Unsent", 3, "/sync")],
        [new("today", "Today", [new(Murphys, true, [new(Guid.NewGuid(), At, "In person")],
            [new(Guid.NewGuid(), At, OrderStanding.ReadyToSend, 12)])], "No visits scheduled today"),
         new("unplanned", "Unplanned today", [new(Nolans, false, [],
            [new(Guid.NewGuid(), At.AddMinutes(95), OrderStanding.ReadyToSend, 3)])])]);

    private static async Task<string> Render(HomeDayRecord record, RenderFragment? extra = null)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var result = await renderer.RenderComponentAsync<HomeDayView>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(HomeDayView.Record)] = record, [nameof(HomeDayView.AdditionalSections)] = extra }));
            return WebUtility.HtmlDecode(result.ToHtmlString());
        });
    }
}
