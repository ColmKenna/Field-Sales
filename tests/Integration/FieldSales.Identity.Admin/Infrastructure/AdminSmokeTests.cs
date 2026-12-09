using System.Net;
using AngleSharp;
using AngleSharp.Dom;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

[Trait("Category", "Integration")]
public class AdminSmokeTests : IClassFixture<AdminWebFactory>
{
    private readonly HttpClient _client;

    public AdminSmokeTests(AdminWebFactory factory)
    {
        // By default, the factory won't follow redirects. 
        // For our smoke tests, we are directly requesting the pages.
        _client = factory.CreateClient();
    }

    private async Task AssertSuccessfulRenderAsync(string url)
    {
        HttpResponseMessage response = await _client.GetAsync(url);

        // Assert it returns a 200 OK
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Read the content and use AngleSharp to parse the HTML
        string content = await response.Content.ReadAsStringAsync();

        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await context.OpenAsync(req => req.Content(content));

        // Basic heuristic to verify that a full layout was rendered
        // rather than just a partial or an unstyled view
        Assert.NotNull(document.Body);
        Assert.NotNull(document.Head);
    }

    [Theory]
    [InlineData("/Admin/Apis")]
    [InlineData("/Admin/ApiScopes")]
    [InlineData("/Admin/IdentityResources")]
    [InlineData("/Admin/Users")]
    [InlineData("/Admin/Grants")]
    [InlineData("/Admin/AuditLogs")]
    [InlineData("/Admin/Diagnostics")]
    public async Task Should_Return200AndRenderLayout_When_RequestingAdminIndex(string path) =>
        await AssertSuccessfulRenderAsync(path);

    [Fact]
    public async Task Should_Return200AndRenderAdminLayout_When_RequestingClientsIndex()
    {
        HttpResponseMessage response = await _client.GetAsync("/Admin/Clients");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await context.OpenAsync(req => req.Content(content));

        Assert.NotNull(document.QuerySelector("aside.sidebar"));
    }

    [Fact]
    public async Task Should_Return200AndRenderRootLayout_When_RequestingAccountLogin()
    {
        HttpResponseMessage response = await _client.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await context.OpenAsync(req => req.Content(content));

        Assert.Null(document.QuerySelector("aside.sidebar"));
    }
}