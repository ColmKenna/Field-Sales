using System.Net;
using FieldSales.StaffAccess;

namespace FieldSales.Web.Tests;

/// <summary>A Directory or Coverage page answers an API failure the way catalogue pages do: a missing record is 404, an
/// expired token asks the user to sign in again, a refusal of access goes to the access-denied flow, and anything else
/// is a 503 rather than the API's own status.</summary>
[Trait("Category", "Integration")]
public sealed class StaffApiFailurePageTests
{
    public static TheoryData<string, string, HttpStatusCode> Pages => new()
    {
        { "/Coverage/Unassigned", BusinessRoles.SalesManager, HttpStatusCode.NotFound },
        { "/Coverage/Unassigned", BusinessRoles.SalesManager, HttpStatusCode.Unauthorized },
        { "/Coverage/Unassigned", BusinessRoles.SalesManager, HttpStatusCode.Forbidden },
        { "/Coverage/Unassigned", BusinessRoles.SalesManager, HttpStatusCode.InternalServerError },
        { "/Coverage/Unassigned", BusinessRoles.SalesManager, HttpStatusCode.TooManyRequests },
        { "/HeadOffice/Customers", BusinessRoles.HeadOfficeUser, HttpStatusCode.NotFound },
        { "/HeadOffice/Customers", BusinessRoles.HeadOfficeUser, HttpStatusCode.Unauthorized },
        { "/HeadOffice/Customers", BusinessRoles.HeadOfficeUser, HttpStatusCode.Forbidden },
        { "/HeadOffice/Customers", BusinessRoles.HeadOfficeUser, HttpStatusCode.InternalServerError },
        { "/HeadOffice/Customers", BusinessRoles.HeadOfficeUser, HttpStatusCode.TooManyRequests }
    };

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Should_MapApiFailureLikeCataloguePages_When_DirectoryOrCoverageReadFails(string path, string role,
        HttpStatusCode apiStatus)
    {
        using var handler = new FixedReply(apiStatus);
        await using var web = new StaffWebsiteFactory(handler);
        using HttpClient browser = web.CreateBrowser();
        using (var login = await browser.GetAsync("/__test/sign-in?subject=niamh&roles=" + Uri.EscapeDataString(role)))
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        using HttpResponseMessage response = await browser.GetAsync(path);

        switch (apiStatus)
        {
            case HttpStatusCode.NotFound:
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                break;
            case HttpStatusCode.Unauthorized:
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.StartsWith("https://localhost:7201/connect/authorize", response.Headers.Location?.OriginalString);
                break;
            case HttpStatusCode.Forbidden:
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.StartsWith("/AccessDenied", response.Headers.Location?.PathAndQuery ?? response.Headers.Location?.OriginalString);
                break;
            default:
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                break;
        }
        Assert.True(handler.Calls > 0);
    }

    private sealed class FixedReply(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}
