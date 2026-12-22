using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FieldSales.Web.Security;

namespace FieldSales.Web.Tests;

/// <summary>WI-076 agreed scenarios 1, 5 and 11 on the website: the state top right of the product record opens the H-14 panel,
/// which sets it against scripted API replies. The rules and storage are covered by ProductAvailabilityApiTests.</summary>
[Trait("Category", "Integration")]
public sealed class ProductAvailabilityPageTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_ReviewImpactBeforeSendingRetirement_When_UnavailableIsChosen(bool confirm)
    {
        using AvailabilityReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = await SignedInAsync(website);
        string panel = await PageAsync(browser, api.PanelPath);
        Assert.Contains("id=\"state-unavailable\"", panel);
        Assert.DoesNotContain("Stocked in", panel);

        using HttpResponseMessage review = await PostAsync(browser, api.PanelPath, panel, new() { ["State"] = "Unavailable" });
        Assert.Equal(HttpStatusCode.OK, review.StatusCode);
        string html = WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync());
        Assert.Contains("Make SPF30 Sun Lotion 200ml unavailable?", html);
        Assert.Contains("Stocked in 87 locations · 14 orders in 30 days · 2 open orders will still be processed", html);
        Assert.Contains("unsynced tablets are excluded", html);
        Assert.Contains(">Make unavailable</button>", html);
        Assert.Null(api.Sent);
        Assert.Null(api.Retirement);
        if (!confirm)
        {
            Assert.Contains($"href=\"{api.PanelPath}\">Cancel", html);
            Assert.DoesNotContain("Stocked in", await PageAsync(browser, api.PanelPath));
            Assert.Null(api.Retirement);
            return;
        }

        string proof = Regex.Match(html, "name=\"previewProof\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.Contains($"action=\"{api.PanelPath}?handler=Retire\"", html);
        using HttpResponseMessage saved = await PostAsync(browser, api.PanelPath + "?handler=Retire", html,
            new() { ["previewProof"] = proof, ["confirmed"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(api.RecordPath, saved.Headers.Location!.OriginalString);
        Assert.Equal(new ConfirmRetirementRequest("reviewed", true), api.Retirement);
    }

    [Fact] // Scenario 5 (criterion 5, H13.3)
    public async Task Should_ShowTheStateTopRightLinkingToThePanel_When_TheRecordIsOpened()
    {
        using AvailabilityReplyHandler api = new() { Availability = TemporarilyUnavailable };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = await SignedInAsync(website);

        string html = await PageAsync(browser, api.RecordPath);

        string heading = html[html.IndexOf("class=\"product-heading\"", StringComparison.Ordinal)..html.IndexOf("</div>", html.IndexOf("class=\"product-heading\"", StringComparison.Ordinal), StringComparison.Ordinal)];
        Assert.Contains($"href=\"{api.PanelPath}\"", heading);
        Assert.Contains("(x) Back in stock around 25 October</a>", heading);
        Assert.Contains("availability-state not-orderable", heading);
    }

    [Fact]
    public async Task Should_ShowActiveTopRight_When_TheProductIsOrderable()
    {
        using AvailabilityReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = await SignedInAsync(website);

        string html = await PageAsync(browser, api.RecordPath);

        Assert.Contains($"<a class=\"availability-state\" aria-label=\"Availability: Active. Change availability\" href=\"{api.PanelPath}\">Active</a>", html);
    }

    [Fact] // Scenario 1 through the panel, with D7's last change
    public async Task Should_SendTheChoiceWithWhatThePanelShowed_When_SetTemporarilyUnavailableWithADate()
    {
        using AvailabilityReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = await SignedInAsync(website);
        string html = await PageAsync(browser, api.PanelPath);
        Assert.Contains("Now: <strong>Active</strong>", html);
        Assert.Contains("Last changed 2 Sep 2026 by Niamh Byrne", html);
        Assert.Matches("id=\"state-active\"[^>]*checked", html);

        using HttpResponseMessage saved = await PostAsync(browser, api.PanelPath, html,
            new() { ["State"] = "TemporarilyUnavailable", ["ExpectedBack"] = "2026-10-25" });

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(api.RecordPath, saved.Headers.Location!.OriginalString);
        Assert.Equal(new SetProductAvailabilityRequest(ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 10, 25),
            ProductAvailabilityState.Active, null), api.Sent);
    }

    [Fact] // Scenario 4 (D4): the date belongs to Temporarily unavailable
    public async Task Should_SendNoDate_When_ReturnedToActive()
    {
        using AvailabilityReplyHandler api = new() { Availability = TemporarilyUnavailable };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = await SignedInAsync(website);
        string html = await PageAsync(browser, api.PanelPath);
        Assert.Matches("id=\"state-temporarily\"[^>]*checked", html);

        using HttpResponseMessage saved = await PostAsync(browser, api.PanelPath, html, new() { ["State"] = "Active", ["ExpectedBack"] = "2026-10-25" });

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(new SetProductAvailabilityRequest(ProductAvailabilityState.Active, null,
            ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 10, 25)), api.Sent);
    }

    [Theory] // Scenarios 7 and 11: a refused date beside its field, a change made meanwhile above the form
    [InlineData("ExpectedBack", "Choose today or a later date.")]
    [InlineData("", "Availability changed since you opened this. Check it and save again.")]
    public async Task Should_ShowTheRefusal_When_TheApiRefusesTheSave(string field, string error)
    {
        using AvailabilityReplyHandler api = new() { Refusal = (field, error) };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = await SignedInAsync(website);
        string html = await PageAsync(browser, api.PanelPath);

        using HttpResponseMessage refused = await PostAsync(browser, api.PanelPath, html,
            new() { ["State"] = "TemporarilyUnavailable", ["ExpectedBack"] = "2026-09-30" });

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        string page = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        Assert.Contains(error, page);
        Assert.Contains("value=\"2026-09-30\"", page); // What was typed stays.
    }

    [Fact]
    public async Task Should_LinkStateRadiosToInlineErrorSpan_When_StateValidationFails()
    {
        using AvailabilityReplyHandler api = new() { Refusal = ("State", "Choose a valid availability state.") };
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = await SignedInAsync(website);
        string html = await PageAsync(browser, api.PanelPath);

        using HttpResponseMessage refused = await PostAsync(browser, api.PanelPath, html,
            new() { ["State"] = "Active" });

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        string page = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        Assert.Contains("id=\"State-error\"", page);
        Assert.Contains("Choose a valid availability state.", page);
        foreach (string radioId in new[] { "state-active", "state-temporarily", "state-unavailable" })
        {
            Assert.Matches($"id=\"{radioId}\"[^>]*aria-invalid=\"true\"", page);
            Assert.Matches($"id=\"{radioId}\"[^>]*aria-describedby=\"State-error\"", page);
        }
        Assert.DoesNotContain("id=\"ExpectedBack\" aria-invalid=\"true\"", page);
    }

    private static readonly ProductAvailabilityItem TemporarilyUnavailable = new(ProductAvailabilityState.TemporarilyUnavailable,
        new DateOnly(2026, 10, 25), false, "Back in stock around 25 October", new DateTimeOffset(2026, 9, 2, 9, 0, 0, TimeSpan.Zero), "Niamh Byrne");

    private static async Task<HttpClient> SignedInAsync(StaffWebsiteFactory website)
    {
        HttpClient browser = website.CreateBrowser();
        using HttpResponseMessage response = await browser.GetAsync(
            $"/__test/sign-in?subject=niamh&roles={Uri.EscapeDataString(StaffRoles.HeadOfficeUser)}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return browser;
    }

    private static async Task<string> PageAsync(HttpClient browser, string path)
    {
        using HttpResponseMessage response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient browser, string path, string html, Dictionary<string, string> form)
    {
        Match token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        form["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value);
        foreach (string hidden in new[] { "CurrentState", "CurrentExpectedBack" })
            form[hidden] = Regex.Match(html, $"name=\"{hidden}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        return browser.PostAsync(path, new FormUrlEncodedContent(form));
    }

    private sealed class AvailabilityReplyHandler : HttpMessageHandler
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string RecordPath => $"/HeadOffice/Products/{Id}";
        public string PanelPath => $"/HeadOffice/Products/{Id}/Availability";
        public ProductAvailabilityItem Availability { get; init; } = new(ProductAvailabilityState.Active, null, true, "Active",
            new DateTimeOffset(2026, 9, 2, 9, 0, 0, TimeSpan.Zero), "Niamh Byrne");
        public (string Field, string Error)? Refusal { get; init; }
        public SetProductAvailabilityRequest? Sent { get; private set; }
        public ConfirmRetirementRequest? Retirement { get; private set; }

        private ProductDetails Details => new(new ProductItem(Id, "SUN-0342", "SPF30 Sun Lotion 200ml", Guid.NewGuid(), "Each"), [],
            new ProductPriceItem(new DateOnly(2026, 9, 1), 9.99m), [new ProductPriceItem(new DateOnly(2026, 9, 1), 9.99m)], [],
            Availability: Availability);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == $"/catalogue/products/{Id}/retirement-impact")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RetirementPreview(87, 14, 2, 30, "reviewed")) };
            if (request.Method == HttpMethod.Post && path == $"/catalogue/products/{Id}/retirement")
            {
                Retirement = await request.Content!.ReadFromJsonAsync<ConfirmRetirementRequest>(cancellationToken);
                return new(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Get && path == $"/catalogue/products/{Id}")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Details) };
            if (request.Method == HttpMethod.Get && path == $"/catalogue/products/{Id}/order-units")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<ProductOrderUnit>()) };
            if (request.Method == HttpMethod.Put && path == $"/catalogue/products/{Id}/availability")
            {
                Sent = await request.Content!.ReadFromJsonAsync<SetProductAvailabilityRequest>(cancellationToken);
                return Refusal switch
                {
                    null => new(HttpStatusCode.NoContent),
                    ("", var error) => new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new ProductSaveError("", error)) },
                    var (field, error) => new(HttpStatusCode.BadRequest)
                        { Content = JsonContent.Create(new ProductValidationErrors(new() { [field] = [error] })) }
                };
            }
            throw new InvalidOperationException($"Unexpected catalogue request: {request.Method} {request.RequestUri}");
        }
    }
}
