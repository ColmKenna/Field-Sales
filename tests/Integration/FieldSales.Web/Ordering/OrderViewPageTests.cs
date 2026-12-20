using System.Net;
using System.Net.Http.Json;
using FieldSales.Ordering.Contracts;
using FieldSales.Web.Security;

namespace FieldSales.Web.Tests;

/// <summary>WI-069 agreed scenarios W1, L1, L2, L5, L6, R1, R2 and R3: the Worklist (H-01), the order list (H-31) and the order
/// record (H-02) against scripted API replies. The list's filters and values are covered by OrderViewApiTests.</summary>
[Trait("Category", "Integration")]
public sealed partial class OrderViewPageTests
{
    // Thursday 1 October 2026; Dublin is an hour ahead of UTC.
    private static readonly DateOnly Day = new(2026, 10, 1);
    private static readonly DateTimeOffset FourPm = new(2026, 10, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly Guid Byrnes = Guid.Parse("1a2b3c4d-0000-0000-0000-000000000001");
    private static readonly Guid Careys = Guid.Parse("5e6f7a8b-0000-0000-0000-000000000002");

    [Fact]
    public async Task Should_ReadNothingNeedsADecisionWithNoAction_When_ThereIsNothingToDecide()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, "/HeadOffice");

        string worklist = Between(html, "class=\"worklist\"", "</section>");
        Assert.Contains("Nothing needs a decision.", worklist);
        Assert.DoesNotContain("<button", worklist);
        Assert.DoesNotContain("<form", worklist);
        Assert.Contains("<a href=\"/HeadOffice/Orders\">View orders ></a>", worklist);
        Assert.True(html.IndexOf("Nothing needs a decision.", StringComparison.Ordinal) < html.IndexOf("View orders", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_OpenOnTodaysPendingOrders_When_HeadOfficeOpensTheOrderList()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, "/HeadOffice/Orders");

        // The page asks for the default list: page 1, no status or date, so the API chooses today's Pending.
        Assert.Equal("/ordering/orders?page=1", api.ListQuery);
        Assert.Contains("<option value=\"Pending\" selected=\"selected\">Pending</option>", html);
        string row = Between(html, $"data-order=\"{Byrnes}\"", "</tr>");
        Assert.Contains($"<a href=\"/HeadOffice/Orders/{Byrnes}\">O-1A2B3C4D</a>", row);
        Assert.Contains("<td>Byrne's, Aughrim</td>", row);
        Assert.Contains("<td>Colm Kenna</td>", row);
        Assert.Contains("<td>Pending - 4pm</td>", row);
        Assert.Contains("€412.60", row);
    }

    [Fact] // WCAG 2.2 SC 1.4.10 and 2.1.1: at 320px the list scrolls sideways in a region the keyboard can reach.
    public async Task Should_ListOrdersInANamedFocusableScrollRegion_When_TheListIsShown()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, "/HeadOffice/Orders");

        Assert.Contains("<div class=\"table-scroll\" role=\"region\" tabindex=\"0\" aria-label=\"Orders\">", html);
        Assert.DoesNotContain("scroll-region", html);
        Assert.True(html.IndexOf("class=\"table-scroll\"", StringComparison.Ordinal) < html.IndexOf("<table class=\"order-list\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_ShowTheCutOffInDublinTime_When_AnOrderIsPending()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, "/HeadOffice/Orders");

        // A Friday 1pm cut-off, and an order received while acceptance had no cut-off for it.
        Assert.Contains("<td>Pending - 1pm</td>", Between(html, $"data-order=\"{Careys}\"", "</tr>"));
        Assert.Contains("<td>Pending</td>", Between(html, "data-order=\"00000000-0000-0000-0000-000000000003\"", "</tr>"));
    }

    [Fact]
    public async Task Should_CountTheDaysOrdersInTheFooter_When_TheListIsShown()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, "/HeadOffice/Orders");

        Assert.Contains("<p data-orders-footer>58 orders today · 41 Pending until 4pm</p>", html);
    }

    [Fact]
    public async Task Should_OfferNoActions_When_ListingOrders()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = Between(await PageAsync(browser, "/HeadOffice/Orders"), "<main", "</main>");

        Assert.Equal(1, Count(html, "<form"));
        Assert.Contains("<form method=\"get\" class=\"order-filters\"", html);
        Assert.DoesNotContain("method=\"post\"", html);
        Assert.DoesNotContain("__RequestVerificationToken", html);
        Assert.Equal(1, Count(html, "<button"));
    }

    [Fact]
    public async Task Should_ShowWhoCapturedItTheTimesTheLinesAndBothTotals_When_OpeningAnOrder()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, $"/HeadOffice/Orders/{Careys}");

        Assert.Contains("<h1>O-5E6F7A8B <span>Carey's Pharmacy, Arklow</span></h1>", html);
        Assert.Contains("Captured by Colm Kenna · taken Mon 21 Sep · received 21 Sep 16:42 · accepted automatically 21 Sep 17:10", html);
        string lines = Between(html, "id=\"lines-heading\"", "</section>");
        Assert.Contains("Lines (2)", lines);
        string cream = Between(lines, "data-line=\"HC-75\"", "</tr>");
        Assert.Contains("Hand Cream 75ml", cream);
        Assert.Contains("<td>48</td>", cream);
        Assert.Contains("<td>€3.42</td>", cream);
        Assert.Contains("<td>Base price</td>", cream);
        Assert.Contains("€164.16", cream);
        Assert.Contains("<td>1.5 kg</td>", Between(lines, "data-line=\"TEA-KG\"", "</tr>"));
        Assert.Contains("<dt>Total as captured</dt>", html);
        Assert.Contains("<dd data-total-captured>€170.91</dd>", html);
        Assert.Contains("<dt>Total accepted</dt>", html);
        Assert.Contains("<dd data-total-accepted>€170.91</dd>", html);
    }

    [Fact] // WI-070 amended R2: decisions come only before the cut-off, so an accepted order offers none.
    public async Task Should_OfferNoDecisionOrEditControls_When_ViewingAnAcceptedOrder()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        {
            string html = await PageAsync(browser, $"/HeadOffice/Orders/{Careys}");
            string main = Between(html, "<main", "</main>");
            Assert.DoesNotContain("<form", main);
            Assert.DoesNotContain("<input", main);
            Assert.DoesNotContain("<select", main);
            Assert.DoesNotContain("<button", main);
            Assert.DoesNotContain("Accept", main); // "accepted" in the times and totals is lower case.
            Assert.DoesNotContain("Partial", main);
            Assert.DoesNotContain("Release", main);
        }
    }

    [Fact]
    public async Task Should_ShowTheNotesSection_When_TheOrderHasNoNotes()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, $"/HeadOffice/Orders/{Byrnes}");

        string notes = Between(html, "id=\"notes-heading\"", "</section>");
        Assert.Contains("Notes on this order", notes);
        Assert.Contains("No notes on this order.", notes);
        // Pending: no accepted total yet, and the cut-off it waits for.
        Assert.Contains("<p data-order-status>Pending - accepted at 4pm unless held</p>", html);
        Assert.Contains("<dd data-total-accepted>— not accepted yet</dd>", html);
    }

    private static int Count(string text, string value) =>
        (text.Length - text.Replace(value, "", StringComparison.Ordinal).Length) / value.Length;

    private static string Between(string html, string start, string end)
    {
        int from = html.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Missing {start}");
        int to = html.IndexOf(end, from, StringComparison.Ordinal);
        return html[from..(to < 0 ? html.Length : to)];
    }

    private static async Task SignInAsync(HttpClient browser)
    {
        using HttpResponseMessage response = await browser.GetAsync(
            $"/__test/sign-in?subject=niamh&roles={Uri.EscapeDataString(StaffRoles.HeadOfficeUser)}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string> PageAsync(HttpClient browser, string path)
    {
        using HttpResponseMessage response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Answers the order list with three of today's Pending orders and the two records; anything else fails the test.</summary>
    private sealed partial class OrderReplyHandler : HttpMessageHandler
    {
        public string? ListQuery { get; private set; }

        private OrderListPage List => new(Day, Day, OrderViewContract.Pending, 1, 41,
            [
                new OrderListItem(Byrnes, "O-1A2B3C4D", "Byrne's, Aughrim", "Colm Kenna", OrderViewContract.Pending, FourPm, 412.60m),
                new OrderListItem(Careys, "O-5E6F7A8B", "Carey's Pharmacy, Arklow", "Colm Kenna", OrderViewContract.Pending,
                    new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero), 2924.16m),
                new OrderListItem(Guid.Parse("00000000-0000-0000-0000-000000000003"), "O-00000000", "Hickey's, Rathdrum", "Aoife Byrne",
                    OrderViewContract.Pending, null, 84.40m)
            ], 58, 41, new TimeOnly(16, 0),
            [new OrderListChoice(Byrnes.ToString(), "Byrne's, Aughrim"), new OrderListChoice(Careys.ToString(), "Carey's Pharmacy, Arklow")],
            [new OrderListChoice("colm", "Colm Kenna"), new OrderListChoice("aoife", "Aoife Byrne")], DayHeld);

        private static OrderRecord Record(Guid id) => id == Careys
            ? new(Careys, "O-5E6F7A8B", "Carey's Pharmacy, Arklow", "Colm Kenna", new DateOnly(2026, 9, 21),
                new DateTimeOffset(2026, 9, 21, 15, 42, 0, TimeSpan.Zero), OrderViewContract.Accepted,
                new DateTimeOffset(2026, 9, 21, 15, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 9, 21, 16, 10, 0, TimeSpan.Zero), [],
                [
                    new OrderRecordLine("HC-75", "Hand Cream 75ml", 48m, "Each", 3.42m, "Base price", 164.16m),
                    new OrderRecordLine("TEA-KG", "Loose Tea", 1.5m, "kg", 4.50m, "Base price", 6.75m)
                ], 170.91m, 170.91m)
            : new(Byrnes, "O-1A2B3C4D", "Byrne's, Aughrim", "Colm Kenna", Day, FourPm.AddHours(-3), OrderViewContract.Pending, FourPm,
                null, [], [new OrderRecordLine("SUN-30", "SPF30 Sun Lotion 200ml", 20m, "Each", 20.63m, "Base price", 412.60m)],
                412.60m, null, Actions: [OrderViewContract.Hold, OrderViewContract.Reject]);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("test-access-token", request.Headers.Authorization!.Parameter);
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == OrderViewContract.OrdersPath)
            {
                ListQuery = request.RequestUri.PathAndQuery;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(List) };
            }
            foreach (Guid id in new[] { Byrnes, Careys })
                if (request.Method == HttpMethod.Get && path == OrderViewContract.OrderPath(id))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Record(id)) };
            if (HeldReply(request) is { } held) return held;
            if (NotesReply(request) is { } annotated) return annotated;
            if (RemovedLinesReply(request) is { } removed) return removed;
            if (await DespatchReplyAsync(request, cancellationToken) is { } despatch) return despatch;
            if (await DecideAsync(request, cancellationToken) is { } decided) return decided;
            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}");
        }
    }
}
