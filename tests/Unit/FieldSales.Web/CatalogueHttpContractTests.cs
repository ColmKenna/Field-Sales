using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class CatalogueHttpContractTests
{
    [Theory]
    [InlineData("""{"category":{"name":"Tea"},"breadcrumb":[],"children":[],"products":[]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"category":{"name":"Tea"},"breadcrumb":[],"children":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"category":null,"breadcrumb":[],"children":[],"products":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"category":{"name":"Tea"},"breadcrumb":null,"children":[],"products":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"category":{"name":"Tea"},"breadcrumb":[],"children":null,"products":[]}""", CatalogueReadStatus.Unavailable)]
    public Task CategoryDetails_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.DetailsAsync(Guid.Empty, token));

    [Theory]
    [InlineData("""{"product":{"name":"Tea","code":"T","unit":"box"},"breadcrumb":[],"priceHistory":[],"attributes":[],"quantityBreaks":[],"availability":{"label":"Available"}}""", CatalogueReadStatus.Found)]
    [InlineData("""{"product":{"name":"Tea","code":"T","unit":"box"},"breadcrumb":[],"priceHistory":[],"attributes":[],"quantityBreaks":[],"availability":{}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"product":null,"breadcrumb":[],"priceHistory":[],"attributes":[],"quantityBreaks":[],"availability":{"label":"Available"}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"product":{"name":"Tea","code":"T","unit":"box"},"breadcrumb":null,"priceHistory":[],"attributes":[],"quantityBreaks":[],"availability":{"label":"Available"}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"product":{"name":"Tea","code":"T","unit":"box"},"breadcrumb":[],"priceHistory":null,"attributes":[],"quantityBreaks":[],"availability":{"label":"Available"}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"product":{"name":"Tea","code":"T","unit":"box"},"breadcrumb":[],"priceHistory":[],"attributes":null,"quantityBreaks":[],"availability":{"label":"Available"}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"product":{"name":"Tea","code":"T","unit":"box"},"breadcrumb":[],"priceHistory":[],"attributes":[]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"product":{"code":"T","unit":"box"},"breadcrumb":[],"priceHistory":[],"attributes":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"product":{"name":"Tea"},"breadcrumb":[],"priceHistory":[],"attributes":[],"quantityBreaks":[null]}""", CatalogueReadStatus.Unavailable)]
    public Task ProductDetails_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ProductDetailsAsync(Guid.Empty, token));

    [Theory]
    [InlineData("""{"subject":"rep","roles":[]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"subject":" ","roles":[]}""", CatalogueReadStatus.Unavailable)]
    public Task Session_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.StaffSessionAsync(token));

    [Theory]
    [InlineData("""{"items":[{"code":"T","name":"Tea","breadcrumb":[{"name":"Food"}],"state":"Active","unit":"box"}],"categories":[{"path":"Food"}],"brands":[{"name":"Acme"}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"items":[{"code":"T","name":"Tea","breadcrumb":[],"state":"Active","unit":"box","primaryBrand":{"name":"Acme"}}],"categories":[],"brands":[]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"items":[null],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"name":"Tea","breadcrumb":[],"state":"Active","unit":"box"}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"code":"T","breadcrumb":[],"state":"Active","unit":"box"}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"code":"T","name":"Tea","state":"Active","unit":"box"}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"code":"T","name":"Tea","breadcrumb":[null],"state":"Active","unit":"box"}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"code":"T","name":"Tea","breadcrumb":[{}],"state":"Active","unit":"box"}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"code":"T","name":"Tea","breadcrumb":[],"unit":"box"}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"code":"T","name":"Tea","breadcrumb":[],"state":"Active"}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"code":"T","name":"Tea","breadcrumb":[],"state":"Active","unit":"box","primaryBrand":{}}],"categories":[],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[null],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[{}],"brands":[]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[],"brands":[null]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[],"brands":[{}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[],"brands":[],"totalCount":180,"page":2,"pageSize":50}""", CatalogueReadStatus.Found)]
    [InlineData("""{"items":[],"categories":[],"brands":[],"totalCount":-1,"page":1,"pageSize":50}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[],"brands":[],"totalCount":0,"page":0,"pageSize":50}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[],"brands":[],"totalCount":0,"page":1,"pageSize":0}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[],"brands":[],"totalCount":0,"page":-2,"pageSize":50}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"categories":[],"brands":[],"totalCount":0,"page":1,"pageSize":-5}""", CatalogueReadStatus.Unavailable)]
    public Task Search_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.SearchProductsAsync("tea", null, null, token));

    [Theory]
    [InlineData("""{"items":[],"availableLists":[],"selectedList":{"key":"brands","singularLabel":"Brand","pluralLabel":"Brands","requiredUsageSources":[]}}""", CatalogueReadStatus.Found)]
    [InlineData("""{"items":[{"name":"Tea","usage":{"counts":[]}}],"availableLists":[],"selectedList":{"key":"brands","singularLabel":"Brand","pluralLabel":"Brands","requiredUsageSources":[]}}""", CatalogueReadStatus.Found)]
    [InlineData("""{"items":[null],"availableLists":[],"selectedList":{"key":"brands","singularLabel":"Brand","pluralLabel":"Brands","requiredUsageSources":[]}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"name":null,"usage":{"counts":[]}}],"availableLists":[],"selectedList":{"key":"brands","singularLabel":"Brand","pluralLabel":"Brands","requiredUsageSources":[]}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[{"name":"Tea"}],"availableLists":[],"selectedList":{"key":"brands","singularLabel":"Brand","pluralLabel":"Brands","requiredUsageSources":[]}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"selectedList":{"key":"brands","singularLabel":"Brand","pluralLabel":"Brands","requiredUsageSources":[]}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":null,"availableLists":[],"selectedList":{"key":"brands","singularLabel":"Brand","pluralLabel":"Brands","requiredUsageSources":[]}}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"items":[],"availableLists":[],"selectedList":null}""", CatalogueReadStatus.Unavailable)]
    public Task ReferenceList_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReferenceListAsync("brands", false, token));

    [Theory]
    [InlineData("""{"name":"Tea","usage":{"counts":[]}}""", CatalogueReadStatus.Found)]
    [InlineData("""{"name":"Tea"}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"name":null,"usage":{"counts":[]}}""", CatalogueReadStatus.Unavailable)]
    public Task ReferenceItem_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReferenceItemAsync("brands", Guid.Empty, token));

    [Theory]
    [InlineData("""{"name":"Trade","shape":"Percentage","overrides":[{"code":"T","name":"Tea","unit":"box"}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"name":"Trade","shape":"Percentage","overrides":[{"code":"T","name":"Tea"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"name":null,"shape":"Percentage","overrides":[{"code":"T","name":"Tea","unit":"box"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"name":"Trade","shape":"Percentage","overrides":null}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"name":"Trade","shape":null,"overrides":[{"code":"T","name":"Tea","unit":"box"}]}""", CatalogueReadStatus.Unavailable)]
    public Task PriceTier_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReadPriceTierAsync(Guid.Empty, token));

    [Theory]
    [InlineData("""[{"name":"Retail","shape":"PriceList"}]""", CatalogueReadStatus.Found)]
    [InlineData("""[{"name":"Retail","shape":"unknown"}]""", CatalogueReadStatus.Unavailable)]
    public Task PriceTiers_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReadPriceTiersAsync(token));

    [Theory]
    [InlineData("""{"heldTierIds":[],"tiers":[{"name":"Trade","shape":"Percentage"}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"heldTierIds":[],"tiers":[{"name":"Trade","shape":"unknown"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"heldTierIds":null,"tiers":[{"name":"Trade","shape":"Percentage"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"heldTierIds":[],"tiers":null}""", CatalogueReadStatus.Unavailable)]
    public Task CustomerTiers_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReadCustomerTiersAsync(Guid.Empty, token));

    [Theory]
    [InlineData("""{"mostOrdered":[],"found":[{"code":"T","name":"Tea","unit":"box"}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"mostOrdered":[],"found":[{"name":"Tea","unit":"box"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"mostOrdered":null,"found":[{"code":"T","name":"Tea","unit":"box"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"mostOrdered":[],"found":null}""", CatalogueReadStatus.Unavailable)]
    public Task PriceSample_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.CustomerPriceSampleAsync(Guid.Empty, [], null, token));

    [Theory]
    [InlineData("""{"status":"All","orders":[{"reference":"O-1","location":"North","rep":"Alex","status":"Held"}],"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"status":"All","orders":[null],"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[{"location":"North","rep":"Alex","status":"Held"}],"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[{"reference":"O-1","rep":"Alex","status":"Held"}],"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[{"reference":"O-1","location":"North","status":"Held"}],"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[{"reference":"O-1","location":"North","rep":"Alex"}],"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[],"locations":[],"reps":[null]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[],"locations":[],"reps":[{"name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[],"locations":[],"reps":[{"value":"rep"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":null,"orders":[],"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":null,"locations":[],"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[],"locations":null,"reps":[{"value":"rep","name":"Alex"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"status":"All","orders":[],"locations":[],"reps":null}""", CatalogueReadStatus.Unavailable)]
    public Task Orders_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReadOrdersAsync(null, null, null, null, null, 1, token));

    [Theory]
    [InlineData("""{"orders":[{"reference":"O-1","location":"North","note":"Review"}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"orders":[{"reference":"O-1","location":"North"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"orders":null}""", CatalogueReadStatus.Unavailable)]
    public Task HeldOrders_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReadHeldOrdersAsync(1, token));

    [Theory]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":["Check stock"],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List"}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[null],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":[null]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":[{"unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":[{"productName":"Tea","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":[{"productName":"Tea","unit":"box","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[null]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":null,"location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":null,"capturedBy":"Alex","status":"Held","notes":[],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":null,"status":"Held","notes":[],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":null,"notes":[],"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":null,"lines":[{"productName":"Tea","unit":"box","priceLabel":"List","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","capturedBy":"Alex","status":"Held","notes":[],"lines":null}""", CatalogueReadStatus.Unavailable)]
    public Task Order_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReadOrderAsync(Guid.Empty, token));

    [Theory]
    [InlineData("""{"reference":"O-1","location":"North","status":"Accepted","lines":[{"productCode":"T","productName":"Tea","unit":"box","sent":[]}]}""", CatalogueReadStatus.Found)]
    [InlineData("""{"reference":"O-1","location":"North","status":"Accepted","lines":[{"productCode":"T","productName":"Tea","unit":"box"}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":null,"location":"North","status":"Accepted","lines":[{"productCode":"T","productName":"Tea","unit":"box","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":null,"status":"Accepted","lines":[{"productCode":"T","productName":"Tea","unit":"box","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","status":null,"lines":[{"productCode":"T","productName":"Tea","unit":"box","sent":[]}]}""", CatalogueReadStatus.Unavailable)]
    [InlineData("""{"reference":"O-1","location":"North","status":"Accepted","lines":null}""", CatalogueReadStatus.Unavailable)]
    public Task Despatch_ValidatesResponseContent(string body, CatalogueReadStatus expected) =>
        AssertReadAsync(body, expected, (client, token) => client.ReadDespatchFormAsync(Guid.Empty, token));

    private static async Task AssertReadAsync<T>(string body, CatalogueReadStatus expected,
        Func<CatalogueApiClient, CancellationToken, Task<CatalogueReadResult<T>>> read)
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") })))
            { BaseAddress = new Uri("https://api.test") };

        var result = await read(Client(http, services), CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == CatalogueReadStatus.Found, result.Value is not null);
    }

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

    [Fact]
    public async Task ProductSearch_EncodesPaginationAndIncludeChoicesParameters()
    {
        using var services = TokenServices();
        using var http = new HttpClient(new ReplyHandler((request, _) =>
        {
            Assert.Equal("/catalogue/products/search", request.RequestUri!.AbsolutePath);
            var parameters = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal("SPF30", parameters["q"].ToString());
            Assert.Equal("2", parameters["page"].ToString());
            Assert.Equal("20", parameters["pageSize"].ToString());
            Assert.Equal("false", parameters["includeChoices"].ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new ProductSearchResponse([], [], [], 42, 2, 20))
            });
        })) { BaseAddress = new Uri("https://api.test") };
        var result = await Client(http, services).SearchProductsAsync("SPF30", null, null,
            page: 2, pageSize: 20, includeChoices: false, cancellationToken: CancellationToken.None);
        Assert.True(result.Found);
        Assert.Equal(42, result.Value!.TotalCount);
        Assert.Equal(2, result.Value.Page);
        Assert.Equal(20, result.Value.PageSize);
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
        Assert.Equal(CatalogueSaveStatus.Unavailable,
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
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            ApplicationName = "test"
        });
        builder.AddServiceDefaults();
        builder.Services.AddHttpClient("staff", client => client.BaseAddress = new Uri("https://api.test"))
            .ConfigurePrimaryHttpMessageHandler(() => new ReplyHandler((_, _) =>
            {
                Interlocked.Increment(ref sent);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            })).AddSafeReadResilience();
        using IHost host = builder.Build();
        using HttpClient http = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("staff");
        using HttpResponseMessage response = await http.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/write"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task PlainClientUnderServiceDefaults_DoesNotRetryOnServiceUnavailable()
    {
        int sent = 0;
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            ApplicationName = "test"
        });
        builder.AddServiceDefaults();
        builder.Services.AddHttpClient("plain", client => client.BaseAddress = new Uri("https://api.test"))
            .ConfigurePrimaryHttpMessageHandler(() => new ReplyHandler((_, _) =>
            {
                Interlocked.Increment(ref sent);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }));
        using IHost host = builder.Build();
        using HttpClient http = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("plain");
        using HttpResponseMessage response = await http.GetAsync("/check");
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
