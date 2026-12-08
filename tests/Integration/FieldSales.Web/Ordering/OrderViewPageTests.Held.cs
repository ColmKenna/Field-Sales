using System.Net;
using System.Net.Http.Json;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Tests;

/// <summary>WI-071 (T-7.2.2): H-06 Held orders, with Release and Reject per row, and H-01's count of orders on hold, against
/// scripted API replies.</summary>
public sealed partial class OrderViewPageTests
{
    private static readonly DateTimeOffset HeldNow = new(2026, 10, 1, 13, 0, 0, TimeSpan.Zero);

    private static HeldOrderList TwoHeld => new(1, 2,
        [
            new HeldOrderItem(Careys, "O-5E6F7A8B", "Carey's Pharmacy, Arklow", "Credit stop - check accounts", HeldNow.AddDays(-2).AddHours(-3)),
            new HeldOrderItem(Byrnes, "O-1A2B3C4D", "Byrne's, Aughrim", "Suspected duplicate of O-10431", HeldNow.AddHours(-5))
        ], HeldNow);

    [Fact]
    public async Task Should_ListEachHeldOrderWithItsNoteAndTimeHeld_When_OrdersAreOnHold()
    {
        using OrderReplyHandler api = new() { HeldList = TwoHeld };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, "/HeadOffice/Orders/Held"), "<main", "</main>");

        Assert.Contains("<h1>Held orders (2)</h1>", main);
        string careys = Between(main, $"data-held-order=\"{Careys}\"", "</tr>");
        Assert.Contains($"<a href=\"/HeadOffice/Orders/{Careys}\">O-5E6F7A8B</a>", careys);
        Assert.Contains("<td>Carey's Pharmacy, Arklow</td>", careys);
        Assert.Contains("<td>Credit stop - check accounts</td>", careys);
        Assert.Contains("<td>2d 3h</td>", careys);
        Assert.Contains("<summary class=\"button secondary\">Reject...</summary>", careys);
        Assert.Contains("never a rule or price that changed after it was captured", careys);
        Assert.Contains("<button type=\"submit\" class=\"button\">Release</button>", careys);
        Assert.Contains("<td>5h</td>", Between(main, $"data-held-order=\"{Byrnes}\"", "</tr>"));
        // Oldest hold first, as the API lists them.
        Assert.True(main.IndexOf(Careys.ToString(), StringComparison.Ordinal) < main.IndexOf(Byrnes.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain("open=", main);
        Assert.Equal(OrderViewContract.HeldPath, api.HeldQuery);
    }

    [Fact]
    public async Task Should_SayNoOrdersAreOnHold_When_NoneAreHeld()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, "/HeadOffice/Orders/Held"), "<main", "</main>");

        Assert.Contains("<h1>Held orders (0)</h1>", main);
        Assert.Contains("<p data-held-empty>No orders on hold.</p>", main);
        Assert.DoesNotContain("<form", main);
    }

    [Fact]
    public async Task Should_ReleaseTheOrderAndSaySo_When_ReleaseIsChosenOnARow()
    {
        using OrderReplyHandler api = new() { HeldList = TwoHeld };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);
        string html = await PageAsync(browser, "/HeadOffice/Orders/Held");

        using HttpResponseMessage released = await PostAsync(browser, $"/HeadOffice/Orders/Held?handler=Release&id={Careys}",
            Between(html, $"data-held-order=\"{Careys}\"", "</tr>"), []);

        Assert.Equal(HttpStatusCode.Redirect, released.StatusCode);
        Assert.Equal("/HeadOffice/Orders/Held", released.Headers.Location!.OriginalString);
        Assert.Equal([(OrderViewContract.ReleasePath(Careys), (string?)null)], api.Decisions);
        Assert.Contains("<p role=\"status\">Released: the order is accepted and will be sent to the warehouse shortly.</p>",
            await PageAsync(browser, "/HeadOffice/Orders/Held"));
    }

    [Fact]
    public async Task Should_KeepThatRowsReasonOpenWithTheError_When_TheReasonIsRefused()
    {
        using OrderReplyHandler api = new() { HeldList = TwoHeld, Refusal = new() { ["reason"] = ["The reason is required."] } };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);
        string html = await PageAsync(browser, "/HeadOffice/Orders/Held");
        string byrnesRow = Between(html, $"data-held-order=\"{Byrnes}\"", "</tr>");

        using HttpResponseMessage refused = await PostAsync(browser, $"/HeadOffice/Orders/Held?handler=Reject&id={Byrnes}", byrnesRow,
            new() { ["Reason"] = "  " });

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        string page = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        string byrnes = Between(page, $"data-held-order=\"{Byrnes}\"", "</tr>");
        Assert.Contains("open=\"open\"", byrnes);
        Assert.Contains("The reason is required.", byrnes);
        Assert.DoesNotContain("open=", Between(page, $"data-held-order=\"{Careys}\"", "</tr>"));

        api.Refusal = null;
        using HttpResponseMessage rejected = await PostAsync(browser, $"/HeadOffice/Orders/Held?handler=Reject&id={Byrnes}", byrnesRow,
            new() { ["Reason"] = "Account on hold" });
        Assert.Equal(HttpStatusCode.Redirect, rejected.StatusCode);
        Assert.Equal((OrderViewContract.RejectPath(Byrnes), "Account on hold"), api.Decisions[^1]);
    }

    [Theory]
    [InlineData(2, "2 orders on hold")]
    [InlineData(1, "1 order on hold")]
    public async Task Should_CountTheOrdersOnHoldAndOpenH06_When_SomeAreHeld(int total, string line)
    {
        using OrderReplyHandler api = new() { HeldList = TwoHeld with { Total = total } };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string worklist = Between(await PageAsync(browser, "/HeadOffice"), "class=\"worklist\"", "</section>");

        Assert.Contains($"<p class=\"worklist-orders\" data-worklist-held><a href=\"/HeadOffice/Orders/Held\">{line} ></a></p>", worklist);
        Assert.True(worklist.IndexOf(line, StringComparison.Ordinal) < worklist.IndexOf("View orders", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_SayHeldOrdersCouldNotBeChecked_When_TheApiIsUnavailable()
    {
        using OrderReplyHandler api = new() { HeldUnavailable = true };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string worklist = Between(await PageAsync(browser, "/HeadOffice"), "class=\"worklist\"", "</section>");

        Assert.Contains("<a href=\"/HeadOffice/Orders/Held\">Couldn't check orders on hold ></a>", worklist);
        Assert.Contains("Nothing needs a decision.", worklist);
    }

    private sealed partial class OrderReplyHandler
    {
        public HeldOrderList? HeldList { get; init; }
        public bool HeldUnavailable { get; init; }
        public string? HeldQuery { get; private set; }

        private HttpResponseMessage? HeldReply(HttpRequestMessage request)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri!.AbsolutePath != OrderViewContract.HeldPath) return null;
            HeldQuery = request.RequestUri.PathAndQuery;
            return HeldUnavailable
                ? new(HttpStatusCode.ServiceUnavailable)
                : new(HttpStatusCode.OK) { Content = JsonContent.Create(HeldList ?? new HeldOrderList(1, 0, [], HeldNow)) };
        }
    }
}
