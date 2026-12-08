using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FieldSales.Ordering.Contracts;
using FieldSales.Web.Security;

namespace FieldSales.Web.Tests;

/// <summary>WI-067 (T-7.1.1) R3: Operations see refused warehouse releases first and send one again. Storage, ordering and
/// replay rules are covered by OrderReleaseApiTests; this page runs against scripted API replies.</summary>
[Trait("Category", "Integration")]
public sealed class ReleasePageTests
{
    private const string PagePath = "/HeadOffice/WarehouseReleases";
    private static readonly Guid Refused = new("aa000000-0000-0000-0000-000000000001");
    private static readonly Guid Waiting = new("bb000000-0000-0000-0000-000000000002");

    [Fact]
    public async Task Should_ShowRefusedReleasesWithTheirReasonBeforeWaitingOnes_When_HeadOfficeOpensReleases()
    {
        using ReleaseReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser, StaffRoles.HeadOfficeUser);

        string index = await PageAsync(browser, "/HeadOffice/Index");
        string page = await PageAsync(browser, PagePath);

        Assert.Contains($"href=\"{PagePath}\"", index);
        Assert.Contains("Refused by the warehouse (1)", page);
        Assert.Contains("Waiting to be sent (1)", page);
        Assert.True(page.IndexOf(Refused.ToString(), StringComparison.Ordinal) < page.IndexOf(Waiting.ToString(), StringComparison.Ordinal));
        Assert.Contains("The warehouse answered 422 Unprocessable Entity: Unknown product P-1", page);
        // 16:00 UTC on a December day is 16:00 in Dublin; 15:00 UTC in July is 16:00 Irish Summer Time.
        Assert.Contains("refused Thu 10 Dec 2026 16:00", page);
        Assert.Contains("next attempt Thu 9 Jul 2026 16:05", page);
        Assert.Contains("2 failed attempts: The warehouse answered 503", page);
        Assert.Single(Regex.Matches(page, "Send again</button>"));
    }

    [Fact]
    public async Task Should_AskTheApiToSendItAgainAndSaySo_When_HeadOfficeSendsARefusedReleaseAgain()
    {
        using ReleaseReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser, StaffRoles.HeadOfficeUser);
        string page = await PageAsync(browser, PagePath);

        using HttpResponseMessage posted = await PostReplayAsync(browser, page, Refused);
        string after = await PageAsync(browser, PagePath);

        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.Equal(PagePath, posted.Headers.Location!.OriginalString);
        Assert.Equal(Refused, api.Replayed);
        Assert.Contains("The release will be sent again shortly, under the same release id.", after);
    }

    [Fact]
    public async Task Should_KeepThePageFromOtherStaff_When_TheyAreNotHeadOffice()
    {
        using ReleaseReplyHandler api = new();
        await using StaffWebsiteFactory website = new(api);
        using HttpClient browser = website.CreateBrowser();
        await SignInAsync(browser, StaffRoles.FieldSalesperson);

        using HttpResponseMessage response = await browser.GetAsync(PagePath);

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(api.Replayed);
    }

    private static async Task SignInAsync(HttpClient browser, string role)
    {
        using HttpResponseMessage response = await browser.GetAsync($"/__test/sign-in?subject=niamh&roles={Uri.EscapeDataString(role)}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string> PageAsync(HttpClient browser, string path)
    {
        using HttpResponseMessage response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> PostReplayAsync(HttpClient browser, string html, Guid releaseId)
    {
        Match token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        return browser.PostAsync(PagePath + "?handler=Replay", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["releaseId"] = releaseId.ToString(), ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value)
        }));
    }

    private sealed class ReleaseReplyHandler : HttpMessageHandler
    {
        public Guid? Replayed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("test-access-token", request.Headers.Authorization!.Parameter);
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == OrderReleaseContract.ReleasesPath)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[]
                    {
                        new OrderReleaseListItem(Refused, Guid.NewGuid(), OrderReleaseContract.Rejected,
                            new DateTimeOffset(2026, 12, 10, 15, 59, 0, TimeSpan.Zero), 1, new DateTimeOffset(2026, 12, 10, 16, 0, 0, TimeSpan.Zero),
                            new DateTimeOffset(2026, 12, 10, 16, 0, 0, TimeSpan.Zero),
                            "The warehouse answered 422 Unprocessable Entity: Unknown product P-1"),
                        new OrderReleaseListItem(Waiting, Guid.NewGuid(), OrderReleaseContract.Pending,
                            new DateTimeOffset(2026, 7, 9, 15, 0, 0, TimeSpan.Zero), 2, new DateTimeOffset(2026, 7, 9, 15, 0, 0, TimeSpan.Zero),
                            new DateTimeOffset(2026, 7, 9, 15, 5, 0, TimeSpan.Zero), "The warehouse answered 503 Service Unavailable.")
                    })
                });
            if (request.Method == HttpMethod.Get && path == FieldSales.Ordering.Contracts.OrderViewContract.HeldPath) // H-01's count
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new FieldSales.Ordering.Contracts.HeldOrderList(1, 0, [], DateTimeOffset.UnixEpoch))
                });
            if (request.Method == HttpMethod.Post && path == OrderReleaseContract.ReplayPath(Refused))
            {
                Replayed = Refused;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}");
        }
    }
}
