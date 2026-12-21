using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;

namespace FieldSales.Web.Tests;

[Trait("Category", "Integration")]
[Trait("Area", "Coverage")]
public sealed class CoveragePageCallsTests
{
    [Fact]
    public async Task Should_CallCoverageRepsAndNeverAssignmentOptions_When_TerritoryOpensWithoutRep()
    {
        using var handler = new RecordingApiHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/coverage/reps" => Ok(new StaffChoice[] { new("colm", "Colm"), new("aoife", "Aoife") }),
            _ => throw new InvalidOperationException("Unexpected API call: " + request.RequestUri)
        });
        await using var web = new StaffWebsiteFactory(handler);
        using var browser = await BrowserAsync(web);

        using var response = await browser.GetAsync("/Coverage/Territory");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Colm", html);
        Assert.Contains("Aoife", html);
        Assert.Equal(new[] { "GET /coverage/reps" }, handler.Requests.ToArray());
        Assert.DoesNotContain(handler.Requests, call => call.Contains("/coverage/assignment-options", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_FilterRegionByCountyNameWithoutCallingTransferReview_When_TerritoryFilterMatches()
    {
        Guid assignmentId = Guid.NewGuid(), regionId = Guid.NewGuid();
        var territory = new RepTerritoryPage(new("colm", "Colm"), new("niamh", "Niamh"), 10,
        [
            new RepTerritoryAssignment(
                new(new(assignmentId, "colm", new(TerritoryLevel.Region, regionId), "AAAAAAAA"), "Leinster"),
                "", false, 10, [], [], ["Wexford", "Wicklow"])
        ]);
        using var handler = new RecordingApiHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/coverage/reps/colm/territory" => Ok(territory),
            _ => throw new InvalidOperationException("Unexpected API call: " + request.RequestUri)
        });
        await using var web = new StaffWebsiteFactory(handler);
        using var browser = await BrowserAsync(web);

        using var response = await browser.GetAsync("/Coverage/Territory?repSubject=colm&filter=wicklow");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Leinster (Region)", html);
        Assert.Contains("Matching Counties: Wicklow", html);
        Assert.Equal(new[] { "GET /coverage/reps/colm/territory" }, handler.Requests.ToArray());
        Assert.DoesNotContain(handler.Requests, call => call.Contains("/coverage/transfers/review", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Preview", "valid")]
    [InlineData("Preview", "invalid")]
    [InlineData("Save", "saved")]
    [InlineData("Save", "invalid")]
    [InlineData("Save", "refreshed")]
    [InlineData("Save", "refusal")]
    public async Task Should_CallAssignmentOptionsAtMostOnce_When_AssignmentsPostHandlerRuns(string handlerName, string outcome)
    {
        Guid countyId = Guid.NewGuid();
        var options = new AssignmentReviewOptions(
            [new("colm", "Colm")],
            [new(new(TerritoryLevel.County, countyId), "Wicklow", "Wicklow (County)")],
            []);
        var impact = new AssignmentImpactDetails("proof-1", "Add", "Wicklow", "Colm", 0, []);
        using var handler = new RecordingApiHandler(request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/coverage/assignment-options") => Ok(options),
            ("POST", "/coverage/assignments/preview") => Ok(impact),
            ("POST", "/coverage/assignments") when outcome == "saved" => Ok(new CoverageMutationResult(true, 0)),
            ("POST", "/coverage/assignments") when outcome == "refreshed" => new(HttpStatusCode.Conflict)
            { Content = JsonContent.Create(new CoverageError("Changed.", Preview: impact with { Proof = "proof-2" })) },
            ("POST", "/coverage/assignments") => new(HttpStatusCode.BadRequest)
            { Content = JsonContent.Create(new CoverageError("Could not save.")) },
            _ => throw new InvalidOperationException($"Unexpected API call: {request.Method} {request.RequestUri}")
        });
        await using var web = new StaffWebsiteFactory(handler);
        using var browser = await BrowserAsync(web);

        using var getPage = await browser.GetAsync("/Coverage/Assignments?repSubject=colm");
        Assert.Equal(HttpStatusCode.OK, getPage.StatusCode);
        string token = WebUtility.HtmlDecode(Regex.Match(await getPage.Content.ReadAsStringAsync(),
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);

        handler.Requests.Clear();
        var fields = new Dictionary<string, string>
        {
            ["RepSubject"] = "colm",
            ["Action"] = outcome == "invalid" ? "" : "Add",
            ["TargetKey"] = $"County:{countyId:D}",
            ["PreviewProof"] = "proof-1",
            ["Confirmed"] = "true",
            ["__RequestVerificationToken"] = token
        };

        using var post = await browser.PostAsync($"/Coverage/Assignments?handler={handlerName}", new FormUrlEncodedContent(fields));

        Assert.Equal(outcome == "saved" ? HttpStatusCode.Redirect : HttpStatusCode.OK, post.StatusCode);
        int optionsCalls = handler.Requests.Count(call => call.StartsWith("GET /coverage/assignment-options", StringComparison.Ordinal));
        Assert.True(optionsCalls <= 1, $"Expected at most 1 assignment-options call, saw {optionsCalls}: {string.Join(", ", handler.Requests)}");
    }

    private static HttpResponseMessage Ok<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static async Task<HttpClient> BrowserAsync(StaffWebsiteFactory web)
    {
        web.Roles.SetRoles("niamh", BusinessRoles.SalesManager);
        var browser = web.CreateBrowser();
        using var login = await browser.GetAsync("/__test/sign-in?subject=niamh&roles=" + Uri.EscapeDataString(BusinessRoles.SalesManager));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return browser;
    }

    private sealed class RecordingApiHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return Task.FromResult(respond(request));
        }
    }
}
