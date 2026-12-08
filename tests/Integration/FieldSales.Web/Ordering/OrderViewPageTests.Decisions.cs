using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Tests;

/// <summary>WI-070 (T-7.2.1) agreed scenarios P1 and P2 on the pages: H-02's Hold, Reject and Release before the cut-off
/// (H2.9), and Held orders on H-31, against scripted API replies.</summary>
public sealed partial class OrderViewPageTests
{
    private static readonly Guid Hickeys = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid Quinns = Guid.Parse("00000000-0000-0000-0000-000000000004");
    private static readonly DateTimeOffset TwoPm = new(2026, 10, 1, 13, 0, 0, TimeSpan.Zero);

    [Fact] // P1: Pending
    public async Task Should_OfferHoldAndRejectWithTheirFields_When_TheOrderIsPending()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Byrnes}"), "<main", "</main>");

        string hold = Between(main, "data-decision=\"Hold\"", "</details>");
        Assert.Contains("<summary class=\"button secondary\">Hold...</summary>", hold);
        Assert.Contains("Hold note (required, internal)", hold);
        Assert.Contains("<textarea maxlength=\"500\"", hold);
        Assert.Contains("name=\"Note\"", hold);
        Assert.Contains("<button type=\"submit\" class=\"button\">Hold order</button>", hold);
        string reject = Between(main, "data-decision=\"Reject\"", "</details>");
        Assert.Contains("Reason (required, the rep and customer see it)", reject);
        Assert.Contains("never a rule or price that changed after it was captured", reject);
        Assert.Contains("<button type=\"submit\" class=\"button\">Reject order</button>", reject);
        Assert.DoesNotContain("data-decision=\"Release\"", main);
        Assert.DoesNotContain("open=", main);
        Assert.DoesNotContain("Hold note (internal)", main);
    }

    [Fact] // P1: Held
    public async Task Should_ShowTheNoteWithReleaseAndReject_When_TheOrderIsHeld()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Hickeys}"), "<main", "</main>");

        Assert.Contains("<p data-order-status>On hold since 1 Oct 14:00 by Orla Byrne</p>", main);
        Assert.Contains("<p data-hold-note>Credit stop - check with accounts</p>", main);
        Assert.Contains("The rep and customer see \"On hold — we'll be in touch\", not this note.", main);
        Assert.Contains("Releasing accepts the order now and sends it to the warehouse", Between(main, "data-decision=\"Release\"", "</details>"));
        Assert.Contains("data-decision=\"Reject\"", main);
        Assert.DoesNotContain("data-decision=\"Hold\"", main);
    }

    [Fact] // P1: Rejected
    public async Task Should_ShowTheReasonWithNoControls_When_TheOrderIsRejected()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string main = Between(await PageAsync(browser, $"/HeadOffice/Orders/{Quinns}"), "<main", "</main>");

        Assert.Contains("<p data-order-status>Rejected — Account on hold (Orla Byrne, 1 Oct 14:30)</p>", main);
        Assert.Contains("<dd data-total-accepted>— rejected</dd>", main);
        Assert.DoesNotContain("<form", main);
        Assert.DoesNotContain("<button", main);
    }

    [Fact] // P1: a decision is sent, and the page says what happened
    public async Task Should_SendTheNoteAndSayTheOrderIsHeld_When_HeadOfficeHoldsAnOrder()
    {
        using OrderReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);
        string html = await PageAsync(browser, $"/HeadOffice/Orders/{Byrnes}");

        using HttpResponseMessage held = await PostAsync(browser, $"/HeadOffice/Orders/{Byrnes}?handler=Hold",
            Between(html, "data-decision=\"Hold\"", "</form>"), new() { ["Note"] = "Credit stop - check with accounts" });

        Assert.Equal(HttpStatusCode.Redirect, held.StatusCode);
        Assert.Equal($"/HeadOffice/Orders/{Byrnes}", held.Headers.Location!.OriginalString);
        Assert.Equal([(OrderViewContract.HoldPath(Byrnes), "Credit stop - check with accounts")], api.Decisions);
        Assert.Contains("<p role=\"status\">The order is on hold.</p>", await PageAsync(browser, $"/HeadOffice/Orders/{Byrnes}"));

        string hickeys = await PageAsync(browser, $"/HeadOffice/Orders/{Hickeys}");
        using HttpResponseMessage released = await PostAsync(browser, $"/HeadOffice/Orders/{Hickeys}?handler=Release",
            Between(hickeys, "data-decision=\"Release\"", "</form>"), []);
        Assert.Equal(HttpStatusCode.Redirect, released.StatusCode);
        Assert.Equal((OrderViewContract.ReleasePath(Hickeys), (string?)null), api.Decisions[^1]);
    }

    [Fact] // P1: a refused reason keeps the form open with what was typed; a moved order says so
    public async Task Should_KeepTheFormOpenWithTheError_When_TheApiRefusesTheReason()
    {
        using OrderReplyHandler api = new() { Refusal = new() { ["reason"] = ["The reason is required."] } };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);
        string html = await PageAsync(browser, $"/HeadOffice/Orders/{Byrnes}");

        using HttpResponseMessage refused = await PostAsync(browser, $"/HeadOffice/Orders/{Byrnes}?handler=Reject",
            Between(html, "data-decision=\"Reject\"", "</form>"), new() { ["Reason"] = "  " });

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        string reject = Between(WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()), "data-decision=\"Reject\"", "</details>");
        Assert.Contains("open=\"open\"", reject);
        Assert.Contains("The reason is required.", reject);

        api.Refusal = null;
        api.Conflict = true;
        using HttpResponseMessage moved = await PostAsync(browser, $"/HeadOffice/Orders/{Byrnes}?handler=Hold",
            Between(html, "data-decision=\"Hold\"", "</form>"), new() { ["Note"] = "Credit stop" });
        Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
        Assert.Contains("The order changed before that could be done; it may have reached its cut-off.", await PageAsync(browser, $"/HeadOffice/Orders/{Byrnes}"));
    }

    [Fact] // P2
    public async Task Should_OfferTheHeldFilterAndCountHeldOrders_When_SomeAreHeld()
    {
        using OrderReplyHandler api = new() { DayHeld = 2 };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser);

        string html = await PageAsync(browser, "/HeadOffice/Orders");

        Assert.Contains("<option value=\"Held\">Held</option>", html);
        Assert.Contains("<option value=\"Rejected\">Rejected</option>", html);
        Assert.Contains("<p data-orders-footer>58 orders today · 41 Pending until 4pm · 2 Held</p>", html);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient browser, string path, string form, Dictionary<string, string> fields)
    {
        Match token = Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        fields["__RequestVerificationToken"] = token.Groups[1].Value;
        return browser.PostAsync(path, new FormUrlEncodedContent(fields));
    }

    private sealed partial class OrderReplyHandler
    {
        public int DayHeld { get; init; }
        public Dictionary<string, string[]>? Refusal { get; set; }
        public bool Conflict { get; set; }
        public List<(string Path, string? Text)> Decisions { get; } = [];

        private static OrderRecord Held => new(Hickeys, "O-00000000", "Hickey's, Rathdrum", "Aoife Byrne", Day, TwoPm.AddHours(-2),
            OrderViewContract.Held, FourPm, null, [], [new OrderRecordLine("SUN-30", "SPF30 Sun Lotion 200ml", 4m, "Each", 21.10m, "Base price", 84.40m)],
            84.40m, null, new OrderDecisionRecord("Credit stop - check with accounts", "Orla Byrne", TwoPm), null,
            [OrderViewContract.Release, OrderViewContract.Reject]);

        private static OrderRecord Rejected => new(Quinns, "O-00000000", "Quinn's, Rathdrum", "Aoife Byrne", Day, TwoPm.AddHours(-2),
            OrderViewContract.Rejected, FourPm, null, [], [new OrderRecordLine("SUN-30", "SPF30 Sun Lotion 200ml", 1m, "Each", 21.10m, "Base price", 21.10m)],
            21.10m, null, null, new OrderDecisionRecord("Account on hold", "Orla Byrne", TwoPm.AddMinutes(30)), []);

        private async Task<HttpResponseMessage?> DecideAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == OrderViewContract.OrderPath(Hickeys))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Held) };
            if (request.Method == HttpMethod.Get && path == OrderViewContract.OrderPath(Quinns))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Rejected) };
            if (request.Method != HttpMethod.Post) return null;
            string? text = path.EndsWith("/hold", StringComparison.Ordinal)
                ? (await request.Content!.ReadFromJsonAsync<OrderHoldRequest>(cancellationToken))!.Note
                : path.EndsWith("/reject", StringComparison.Ordinal)
                    ? (await request.Content!.ReadFromJsonAsync<OrderRejectRequest>(cancellationToken))!.Reason
                    : null;
            Decisions.Add((path, text));
            if (Refusal is not null)
                return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new ProductValidationErrors(Refusal)) };
            return Conflict ? new(HttpStatusCode.Conflict) : new(HttpStatusCode.NoContent);
        }
    }
}