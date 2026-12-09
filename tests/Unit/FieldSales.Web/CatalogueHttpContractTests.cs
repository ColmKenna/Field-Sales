using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class CatalogueHttpContractTests
{
    [Fact]
    public async Task StaffSession_UsesTheTypedBearerClientAndDecodesRoles()
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((request, _) =>
        {
            Assert.Equal("/staff/session", request.RequestUri!.AbsolutePath);
            Assert.Equal("server-held-access-token", request.Headers.Authorization!.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = System.Net.Http.Json.JsonContent.Create(new FieldSales.StaffAccess.StaffSessionResponse("staff", ["Sales Manager"])) });
        })) { BaseAddress = new Uri("https://api.test") };
        var session = await Client(http, services).StaffSessionAsync(CancellationToken.None);
        Assert.True(session.Found);
        Assert.Equal("staff", session.Value!.Subject);
        Assert.Equal(["Sales Manager"], session.Value.Roles);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, CatalogueReadStatus.Missing)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CatalogueReadStatus.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, CatalogueReadStatus.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, CatalogueReadStatus.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, CatalogueReadStatus.Forbidden)]
    public async Task ReadFailures_HaveDistinctPageOutcomes(HttpStatusCode code, CatalogueReadStatus expected)
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((_, _) => Task.FromResult(new HttpResponseMessage(code))))
            { BaseAddress = new Uri("https://api.test") };
        CatalogueApiClient client = Client(http, services);
        var result = await client.ProductDetailsAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.Equal(expected, result.Status);
        Assert.Equal(expected, (await client.SearchProductsAsync("SPF30", null, null, CancellationToken.None)).Status);
        Assert.Equal(expected, (await client.StaffSessionAsync(CancellationToken.None)).Status);
        Assert.Null(result.Value);
        IActionResult page = result.FailureResult();
        switch (expected)
        {
            case CatalogueReadStatus.Missing: Assert.IsType<NotFoundResult>(page); break;
            case CatalogueReadStatus.Unauthorized: Assert.IsType<ChallengeResult>(page); break;
            case CatalogueReadStatus.Forbidden: Assert.IsType<ForbidResult>(page); break;
            default: Assert.Equal(503, Assert.IsType<StatusCodeResult>(page).StatusCode); break;
        }
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task MalformedSuccess_IsUnavailable(string body)
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") })))
            { BaseAddress = new Uri("https://api.test") };
        Assert.Equal(CatalogueReadStatus.Unavailable,
            (await Client(http, services).ProductDetailsAsync(Guid.NewGuid(), CancellationToken.None)).Status);
        Assert.Equal(CatalogueReadStatus.Unavailable,
            (await Client(http, services).SearchProductsAsync("SPF30", null, null, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task ProductSearch_EncodesLiteralQueryAndFiltersAndUsesServerHeldBearerToken()
    {
        Guid category = Guid.NewGuid(), brand = Guid.NewGuid();
        const string query = "A&B / 50% + SPF30";
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((request, _) =>
        {
            Assert.Equal("/catalogue/products/search", request.RequestUri!.AbsolutePath);
            Assert.Equal("server-held-access-token", request.Headers.Authorization!.Parameter);
            var parameters = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal(query, parameters["q"].ToString());
            Assert.Equal(category.ToString(), parameters["categoryId"].ToString());
            Assert.Equal(brand.ToString(), parameters["brandId"].ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new ProductSearchResponse([], [], []))
            });
        })) { BaseAddress = new Uri("https://api.test") };
        var result = await Client(http, services).SearchProductsAsync(query, category, brand, CancellationToken.None);
        Assert.True(result.Found);
        Assert.Empty(result.Value!.Items);
    }

    [Theory]
    [InlineData("""{"items":[null],"categories":[],"brands":[]}""")]
    [InlineData("""{"items":[],"categories":[null],"brands":[]}""")]
    [InlineData("""{"items":[],"categories":[],"brands":[null]}""")]
    [InlineData("""{"items":[{}],"categories":[],"brands":[]}""")]
    public async Task ProductSearch_RejectsIncompleteSuccessfulPayloads(string body)
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") })))
            { BaseAddress = new Uri("https://api.test") };
        Assert.Equal(CatalogueReadStatus.Unavailable,
            (await Client(http, services).SearchProductsAsync("", null, null, CancellationToken.None)).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task MalformedWriteError_IsUnavailable(HttpStatusCode code)
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((_, _) => Task.FromResult(new HttpResponseMessage(code)
            { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") })))
            { BaseAddress = new Uri("https://api.test") };
        CatalogueApiClient client = Client(http, services);
        Assert.Equal(AddProductBasePriceStatus.Unavailable,
            (await client.AddProductBasePriceAsync(Guid.NewGuid(), 1m, new(2026, 1, 1), CancellationToken.None)).Status);
        Assert.Equal(CreateProductStatus.Unavailable,
            (await client.CreateProductAsync("code", "name", Guid.NewGuid(), 1m, CancellationToken.None)).Status);
        Assert.Equal(ReferenceSaveStatus.Unavailable,
            (await client.SaveReferenceNameAsync("brands", null, "name", CancellationToken.None)).Status);
    }

    [Fact]
    public async Task NetworkFailure_IsUnavailableAndCallerCancellationPropagates()
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((_, _) => throw new HttpRequestException("offline")))
            { BaseAddress = new Uri("https://api.test") };
        CatalogueApiClient client = Client(http, services);
        Assert.Equal(CatalogueReadStatus.Unavailable, (await client.RootsAsync(CancellationToken.None)).Status);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RootsAsync(canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CreateAsync("name", null, canceled.Token));
    }

    [Fact]
    public async Task MissingAccessToken_IsUnauthorizedWithoutCallingTheApi()
    {
        using var services = new ServiceCollection().AddLogging().AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, NoTokenHandler>("Test", _ => { }).Services.BuildServiceProvider();
        int calls = 0;
        using var http = new HttpClient(new ReplyHandler((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)); }))
            { BaseAddress = new Uri("https://api.test") };
        Assert.Equal(CatalogueReadStatus.Unauthorized, (await Client(http, services).RootsAsync(CancellationToken.None)).Status);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task CancellationDuringSend_Propagates()
    {
        using var services = TokenServices();
        using CancellationTokenSource canceled = new();
        using var http = new HttpClient(new ReplyHandler(async (_, token) =>
        {
            canceled.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        })) { BaseAddress = new Uri("https://api.test") };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(http, services).RootsAsync(canceled.Token));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public async Task StaffWrite_IsSentExactlyOnceDespiteInheritedRetryPolicy(string method)
    {
        int sent = 0;
        ServiceCollection services = new();
        services.AddLogging();
        services.ConfigureHttpClientDefaults(client => client.AddStandardResilienceHandler());
        services.AddHttpClient("staff", client => client.BaseAddress = new Uri("https://api.test"))
            .ConfigurePrimaryHttpMessageHandler(() => new ReplyHandler((_, _) =>
            {
                Interlocked.Increment(ref sent);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            })).AddSafeReadResilience();
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient http = provider.GetRequiredService<IHttpClientFactory>().CreateClient("staff");
        using HttpResponseMessage response = await http.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/write"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task SafeRead_RetainsRetrySupport()
    {
        int sent = 0;
        ServiceCollection services = new();
        services.AddLogging();
        services.AddHttpClient("staff", client => client.BaseAddress = new Uri("https://api.test"))
            .ConfigurePrimaryHttpMessageHandler(() => new ReplyHandler((_, _) => Task.FromResult(
                new HttpResponseMessage(++sent == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK))))
            .AddSafeReadResilience();
        services.ConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.Zero);
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient http = provider.GetRequiredService<IHttpClientFactory>().CreateClient("staff");
        using HttpResponseMessage response = await http.GetAsync("/read");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, sent);
    }

    [Fact]
    public void Contracts_RoundTripOptionalAndHistoricalFields()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        ProductDetails product = new(new(Guid.NewGuid(), "TEA", "Tea", Guid.NewGuid(), "kg", 0.5m, 1m),
            [new(Guid.NewGuid(), "Category")], new(new(2026, 9, 1), 12.50m),
            [new(new(2026, 9, 1), 12.50m)], [new("colour", "green", true)],
            [new(Guid.NewGuid(), "Brand", true, true)], new(Guid.NewGuid(), "Profile", true), null);
        string json = JsonSerializer.Serialize(product, options);
        ProductDetails copy = JsonSerializer.Deserialize<ProductDetails>(json, options)!;
        Assert.Equal(product.Product, copy.Product);
        Assert.Equal(product.CurrentPrice, copy.CurrentPrice);
        Assert.Equal(product.Brands, copy.Brands);
        Assert.Equal(product.Attributes, copy.Attributes);
        Assert.Equal(product.Profile, copy.Profile);
        Assert.Null(copy.Supplier);
        ProductItem legacy = JsonSerializer.Deserialize<ProductItem>(
            """{"id":"00000000-0000-0000-0000-000000000001","code":"TEA","name":"Tea","categoryId":"00000000-0000-0000-0000-000000000002","unit":"Each"}""", options)!;
        Assert.Null(legacy.QuantityStep);
        Assert.Null(legacy.MinimumQuantity);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal("2026-09-01", document.RootElement.GetProperty("currentPrice").GetProperty("effectiveFrom").GetString());
    }

    public static TheoryData<string, string> ListReads => new()
    {
        { "roots", """[{"id":"8f7a2f9e-6c1b-4a5e-9d3a-0b1c2d3e4f50","name":"Suncare"}]""" },
        { "category-search", """[{"id":"8f7a2f9e-6c1b-4a5e-9d3a-0b1c2d3e4f50","path":"Suncare"}]""" },
        { "category-choices", """[{"id":"8f7a2f9e-6c1b-4a5e-9d3a-0b1c2d3e4f50","path":"Suncare"}]""" },
        { "order-units", """[{"unit":"kg","orders":2}]""" },
        { "releases", """[{"releaseId":"8f7a2f9e-6c1b-4a5e-9d3a-0b1c2d3e4f50","orderId":"8f7a2f9e-6c1b-4a5e-9d3a-0b1c2d3e4f51","status":"Waiting","createdUtc":"2026-12-01T09:00:00Z","attempts":0,"nextAttemptUtc":"2026-12-01T09:00:00Z"}]""" }
    };

    /// <summary>Every list the client reads has its own check: a usable list is found, and a list with a null row is
    /// refused as unavailable rather than shown (the client refuses reply types it has no check for).</summary>
    [Theory]
    [MemberData(nameof(ListReads))]
    public async Task Should_AcceptUsableListAndRefuseNullRow_When_ReadingEachCatalogueList(string read, string usable)
    {
        foreach ((string body, bool found) in new[] { (usable, true), ("[]", true), ("[null]", false) })
        {
            using var services = TokenServices();
            using var http = new HttpClient(new ReplyHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") })))
                { BaseAddress = new Uri("https://api.test") };
            CatalogueApiClient client = Client(http, services);
            Guid id = Guid.NewGuid();
            CatalogueReadStatus status = read switch
            {
                "roots" => (await client.RootsAsync(CancellationToken.None)).Status,
                "category-search" => (await client.SearchCategoriesAsync("sun", CancellationToken.None)).Status,
                "category-choices" => (await client.ProductCategoriesAsync(CancellationToken.None)).Status,
                "order-units" => (await client.ProductOrderUnitsAsync(id, CancellationToken.None)).Status,
                _ => (await client.ReadReleasesAsync(CancellationToken.None)).Status
            };
            Assert.Equal(found ? CatalogueReadStatus.Found : CatalogueReadStatus.Unavailable, status);
        }
    }

    private static ServiceProvider TokenServices() => new ServiceCollection().AddLogging()
        .AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TokenHandler>("Test", _ => { })
        .Services.BuildServiceProvider();

    private static CatalogueApiClient Client(HttpClient http, ServiceProvider services) => new(http,
        new HttpContextAccessor { HttpContext = new DefaultHttpContext { RequestServices = services } });

    private sealed class ReplyHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request, cancellationToken);
    }

    private sealed class NoTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed class TokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            AuthenticationProperties properties = new();
            properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = "server-held-access-token" }]);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity("Test")), properties, "Test")));
        }
    }
}
