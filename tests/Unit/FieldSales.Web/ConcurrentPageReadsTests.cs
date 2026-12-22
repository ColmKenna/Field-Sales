using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FieldSales.Directory.Contracts;
using FieldSales.ReferenceData;
using FieldSales.Web.Coverage;
using FieldSales.Web.Directory;
using FieldSales.Web.Pages.Coverage;
using FieldSales.Web.Pages.HeadOffice.Contacts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Xunit.Abstractions;
using ContactCreateModel = FieldSales.Web.Pages.HeadOffice.Contacts.CreateModel;
using CustomerDetailModel = FieldSales.Web.Pages.HeadOffice.Customers.DetailModel;
using LocationDetailModel = FieldSales.Web.Pages.HeadOffice.Locations.DetailModel;
using ReferenceDataIndexModel = FieldSales.Web.Pages.HeadOffice.ReferenceData.IndexModel;
using TierDetailModel = FieldSales.Web.Pages.HeadOffice.Tiers.DetailModel;

namespace FieldSales.Web.Tests;

/// <summary>Pages read independent APIs at the same time, share one read of the access token and still report the first
/// failure in the order they check their reads.</summary>
[Trait("Category", "Unit")]
public sealed class ConcurrentPageReadsTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Should_SendTheTokenOnEveryCallAndAuthenticateOnce_When_APageReadsSeveralApisAtOnce()
    {
        using var handler = new GatedHandler(3, _ => Json(HttpStatusCode.OK, Array.Empty<DirectoryTypeChoice>()));
        using var host = new StaffApiTestHost(handler);
        var client = host.CreateDirectoryClient();

        DirectoryResult<DirectoryTypeChoice[]>[] reads = await Task.WhenAll(client.LocationTypeChoicesAsync(default),
            client.ContactTypeChoicesAsync(default), client.LocationTypeChoicesAsync(default));

        Assert.All(reads, read => Assert.True(read.Success));
        Assert.Equal(1, host.Authentications);
        Assert.Equal(["server-held-access-token", "server-held-access-token", "server-held-access-token"], handler.Tokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    public async Task Should_ReportTheLocationFailureFirst_When_LocationDetailReadsFailTogether(HttpStatusCode location,
        HttpStatusCode others, Type expected)
    {
        Guid id = Guid.NewGuid();
        using var handler = new GatedHandler(4, request =>
            request.RequestUri!.AbsolutePath == $"/directory/locations/{id}" ? new(location) : new HttpResponseMessage(others));
        using var host = new StaffApiTestHost(handler);
        var page = new LocationDetailModel(host.CreateDirectoryClient()) { PageContext = Context(host) };

        IActionResult result = await page.OnGetAsync(id);

        Assert.IsType(expected, result);
        Assert.Equal(4, handler.Tokens.Count);
    }

    [Fact]
    public async Task Should_ReportTheRosterFailureBeforeTheChoices_When_LinkingFromAShopAndEveryReadFails()
    {
        Guid shop = Guid.NewGuid();
        using var handler = new GatedHandler(3, request => request.RequestUri!.AbsolutePath == $"/directory/locations/{shop}/contacts"
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var host = new StaffApiTestHost(handler);
        var page = new LinkModel(host.CreateDirectoryClient()) { PageContext = Context(host), LocationId = shop };

        Assert.IsType<NotFoundResult>(await page.OnGetAsync());
    }

    [Fact]
    public async Task Should_ShowTheChoices_When_LinkingWithoutAShop()
    {
        using var handler = new GatedHandler(2, request => request.RequestUri!.AbsolutePath == "/directory/contacts/choices"
            ? Json(HttpStatusCode.OK, Array.Empty<ContactChoice>()) : Json(HttpStatusCode.OK, Array.Empty<ContactLocationChoice>()));
        using var host = new StaffApiTestHost(handler);
        var page = new LinkModel(host.CreateDirectoryClient()) { PageContext = Context(host) };

        Assert.IsType<PageResult>(await page.OnGetAsync());
        Assert.Empty(page.Contacts);
        Assert.Empty(page.Locations);
    }

    [Fact]
    public async Task Should_ReadCustomerAndTiersConcurrentlyThenSample_When_LoadingCustomerDetailGet()
    {
        Guid customerId = Guid.NewGuid();
        Guid tierId = Guid.NewGuid();
        string? sampleQuery = null;
        using var handler = new GatedHandler(2, request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == $"/directory/customers/{customerId}") return Json(HttpStatusCode.OK, SampleCustomer(customerId));
            if (path == $"/pricing/customers/{customerId}/tiers") return Json(HttpStatusCode.OK, SampleCustomerTiers(customerId, tierId));
            if (path == $"/pricing/customers/{customerId}/sample")
            {
                sampleQuery = request.RequestUri.Query;
                return Json(HttpStatusCode.OK, SamplePriceSample());
            }
            return new(HttpStatusCode.BadRequest);
        });
        using var host = new StaffApiTestHost(handler);
        var page = new CustomerDetailModel(host.CreateDirectoryClient(), host.CreateCatalogueClient())
        {
            PageContext = Context(host)
        };

        Assert.IsType<PageResult>(await page.OnGetAsync(customerId));
        Assert.Equal(3, handler.Tokens.Count);
        Assert.Equal(customerId, page.Customer.Id);
        Assert.Equal([tierId], page.TierIds);
        Assert.NotNull(page.Tiers);
        Assert.NotNull(page.Sample);
        Assert.Contains($"tierId={tierId}", sampleQuery);
    }

    [Fact]
    public async Task Should_ReadCustomerTiersAndSampleConcurrently_When_UpdatingCustomerSample()
    {
        Guid customerId = Guid.NewGuid();
        Guid heldTierId = Guid.NewGuid();
        Guid tickedTierId = Guid.NewGuid();
        using var handler = new GatedHandler(3, request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == $"/directory/customers/{customerId}") return Json(HttpStatusCode.OK, SampleCustomer(customerId));
            if (path == $"/pricing/customers/{customerId}/tiers") return Json(HttpStatusCode.OK, SampleCustomerTiers(customerId, heldTierId));
            if (path == $"/pricing/customers/{customerId}/sample") return Json(HttpStatusCode.OK, SamplePriceSample());
            return new(HttpStatusCode.BadRequest);
        });
        using var host = new StaffApiTestHost(handler);
        var page = new CustomerDetailModel(host.CreateDirectoryClient(), host.CreateCatalogueClient())
        {
            PageContext = Context(host),
            TierIds = [tickedTierId],
            Find = "Tea"
        };

        Assert.IsType<PageResult>(await page.OnPostSampleAsync(customerId));
        Assert.Equal(3, handler.Tokens.Count);
        Assert.Equal(1, host.Authentications);
        Assert.Equal([tickedTierId], page.TierIds);
        Assert.NotNull(page.Tiers);
        Assert.NotNull(page.Sample);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(false, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    [InlineData(true, HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(true, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    public async Task Should_ReportCustomerFailureFirst_When_CustomerDetailReadsFailTogether(bool ticked,
        HttpStatusCode customerStatus, HttpStatusCode secondaryStatus, Type expected)
    {
        Guid customerId = Guid.NewGuid();
        using var handler = new GatedHandler(ticked ? 3 : 2, request =>
            request.RequestUri!.AbsolutePath == $"/directory/customers/{customerId}"
                ? new(customerStatus)
                : new HttpResponseMessage(secondaryStatus));
        using var host = new StaffApiTestHost(handler);
        var page = new CustomerDetailModel(host.CreateDirectoryClient(), host.CreateCatalogueClient())
        {
            PageContext = Context(host)
        };

        IActionResult result = ticked ? await page.OnPostSampleAsync(customerId) : await page.OnGetAsync(customerId);

        Assert.IsType(expected, result);
        Assert.Equal(ticked ? 3 : 2, handler.Tokens.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_RenderCustomerWithoutTiersOrSample_When_CustomerTiersReadFails(bool ticked)
    {
        Guid customerId = Guid.NewGuid();
        using var handler = new GatedHandler(ticked ? 3 : 2, request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == $"/directory/customers/{customerId}") return Json(HttpStatusCode.OK, SampleCustomer(customerId));
            if (path == $"/pricing/customers/{customerId}/tiers") return new(HttpStatusCode.ServiceUnavailable);
            if (path == $"/pricing/customers/{customerId}/sample") return Json(HttpStatusCode.OK, SamplePriceSample());
            return new(HttpStatusCode.BadRequest);
        });
        using var host = new StaffApiTestHost(handler);
        var page = new CustomerDetailModel(host.CreateDirectoryClient(), host.CreateCatalogueClient())
        {
            PageContext = Context(host)
        };

        IActionResult result = ticked ? await page.OnPostSampleAsync(customerId) : await page.OnGetAsync(customerId);

        Assert.IsType<PageResult>(result);
        Assert.Equal(customerId, page.Customer.Id);
        Assert.Null(page.Tiers);
        Assert.Null(page.Sample);
    }

    [Fact]
    public async Task Should_ReadTierAndProductSearchConcurrently_When_FindIsPresentOnTierDetail()
    {
        Guid tierId = Guid.NewGuid();
        string? searchQuery = null;
        using var handler = new GatedHandler(2, request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == $"/pricing/tiers/{tierId}") return Json(HttpStatusCode.OK, SamplePriceTier(tierId));
            if (path == "/catalogue/products/search")
            {
                searchQuery = request.RequestUri.Query;
                return Json(HttpStatusCode.OK, SampleProductSearch());
            }
            return new(HttpStatusCode.BadRequest);
        });
        using var host = new StaffApiTestHost(handler);
        var page = new TierDetailModel(host.CreateCatalogueClient())
        {
            PageContext = Context(host),
            Find = "  Tea  "
        };

        Assert.IsType<PageResult>(await page.OnGetAsync(tierId));
        Assert.Equal(2, handler.Tokens.Count);
        Assert.Equal(1, host.Authentications);
        Assert.Equal("Tea", page.Find);
        Assert.Contains("q=Tea", searchQuery);
        Assert.Equal(1, page.MatchCount);
        Assert.Single(page.Matches);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    public async Task Should_ReportTierFailureFirst_When_TierDetailReadsFailTogether(HttpStatusCode tierStatus,
        HttpStatusCode searchStatus, Type expected)
    {
        Guid tierId = Guid.NewGuid();
        using var handler = new GatedHandler(2, request =>
            request.RequestUri!.AbsolutePath == $"/pricing/tiers/{tierId}"
                ? new(tierStatus)
                : new HttpResponseMessage(searchStatus));
        using var host = new StaffApiTestHost(handler);
        var page = new TierDetailModel(host.CreateCatalogueClient())
        {
            PageContext = Context(host),
            Find = "Tea"
        };

        IActionResult result = await page.OnGetAsync(tierId);

        Assert.IsType(expected, result);
        Assert.Equal(2, handler.Tokens.Count);
    }

    [Fact]
    public async Task Should_ReadLocationsAndTypesConcurrently_When_LoadingCreateContact()
    {
        using var handler = new GatedHandler(2, request => request.RequestUri!.AbsolutePath == "/directory/contacts/location-choices"
            ? Json(HttpStatusCode.OK, new[] { new ContactLocationChoice(Guid.NewGuid(), "Shop", "Customer", "Dublin") })
            : Json(HttpStatusCode.OK, new[] { new DirectoryTypeChoice(Guid.NewGuid(), "Buyer", null, false) }));
        using var host = new StaffApiTestHost(handler);
        var page = new ContactCreateModel(host.CreateDirectoryClient()) { PageContext = Context(host) };

        Assert.IsType<PageResult>(await page.OnGetAsync(null));
        Assert.Equal(2, handler.Tokens.Count);
        Assert.Equal(1, host.Authentications);
        Assert.Single(page.Locations);
        Assert.Single(page.Types);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    public async Task Should_ReportLocationsFailureFirst_When_CreateContactReadsFailTogether(HttpStatusCode locationsStatus,
        HttpStatusCode typesStatus, Type expected)
    {
        using var handler = new GatedHandler(2, request => request.RequestUri!.AbsolutePath == "/directory/contacts/location-choices"
            ? new(locationsStatus)
            : new HttpResponseMessage(typesStatus));
        using var host = new StaffApiTestHost(handler);
        var page = new ContactCreateModel(host.CreateDirectoryClient()) { PageContext = Context(host) };

        IActionResult result = await page.OnGetAsync(null);

        Assert.IsType(expected, result);
        Assert.Equal(2, handler.Tokens.Count);
    }

    [Theory]
    [InlineData(ReferenceListKeys.LocationTypes)]
    [InlineData(ReferenceListKeys.Brands)]
    public async Task Should_ReadItemAndListConcurrently_When_ConfirmingReferenceDataAction(string listKey)
    {
        Guid itemId = Guid.NewGuid();
        bool isType = ReferenceListKeys.IsDirectoryType(listKey);
        string itemPath = isType ? $"/directory/reference-data/{listKey}/{itemId}" : $"/catalogue/reference-data/{listKey}/{itemId}";
        string listPath = isType ? $"/directory/reference-data/{listKey}" : $"/catalogue/reference-data/{listKey}";
        using var handler = new GatedHandler(2, request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == itemPath) return Json(HttpStatusCode.OK, SampleReferenceItem(itemId));
            if (path == listPath) return Json(HttpStatusCode.OK, SampleReferenceList(listKey, itemId));
            return new(HttpStatusCode.BadRequest);
        });
        using var host = new StaffApiTestHost(handler);
        var page = new ReferenceDataIndexModel(host.CreateCatalogueClient(), host.CreateDirectoryClient())
        {
            PageContext = Context(host),
            ListKey = listKey
        };

        Assert.IsType<PageResult>(await page.OnGetConfirmAsync(itemId));
        Assert.Equal(2, handler.Tokens.Count);
        Assert.Equal(1, host.Authentications);
        Assert.NotNull(page.Confirmation);
        Assert.Equal(itemId, page.Confirmation!.Id);
        Assert.NotNull(page.List);
    }

    [Theory]
    [InlineData(ReferenceListKeys.LocationTypes, HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(ReferenceListKeys.LocationTypes, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    [InlineData(ReferenceListKeys.Brands, HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(ReferenceListKeys.Brands, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    public async Task Should_ReportItemFailureFirst_When_ReferenceDataConfirmReadsFailTogether(string listKey,
        HttpStatusCode itemStatus, HttpStatusCode listStatus, Type expected)
    {
        Guid itemId = Guid.NewGuid();
        bool isType = ReferenceListKeys.IsDirectoryType(listKey);
        string itemPath = isType ? $"/directory/reference-data/{listKey}/{itemId}" : $"/catalogue/reference-data/{listKey}/{itemId}";
        using var handler = new GatedHandler(2, request =>
            request.RequestUri!.AbsolutePath == itemPath
                ? new(itemStatus)
                : new HttpResponseMessage(listStatus));
        using var host = new StaffApiTestHost(handler);
        var page = new ReferenceDataIndexModel(host.CreateCatalogueClient(), host.CreateDirectoryClient())
        {
            PageContext = Context(host),
            ListKey = listKey
        };

        IActionResult result = await page.OnGetConfirmAsync(itemId);

        Assert.IsType(expected, result);
        Assert.Equal(2, handler.Tokens.Count);
    }

    [Fact]
    public async Task Should_ReadLocationActionsAndTransferReviewConcurrently_When_LocationEntryIsPresent()
    {
        var fixture = CreateTransferFixture();
        using var handler = new GatedHandler(2, request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == $"/coverage/locations/{fixture.LocationId}/page/actions") return Json(HttpStatusCode.OK, fixture.Actions);
            if (path == "/coverage/transfers/review") return Json(HttpStatusCode.OK, fixture.Review);
            return new(HttpStatusCode.BadRequest);
        });
        using var host = new StaffApiTestHost(handler);
        var page = CreateTransferPage(host, fixture);

        Assert.IsType<PageResult>(await page.OnGetAsync());
        Assert.Equal(2, handler.Tokens.Count);
        Assert.Equal(1, host.Authentications);
        Assert.Equal(fixture.LocationId, page.ReturnLocationId);
        Assert.Equal("Murphy's Pharmacy", page.ReturnLocationName);
        Assert.Single(page.Visible);
    }

    [Fact]
    public async Task Should_RejectInvalidLocationEntryBeforeAnyNetworkCalls_When_LoadingTransfer()
    {
        var fixture = CreateTransferFixture();
        using var handler = new PageApiHandler(_ => new(HttpStatusCode.OK));
        using var host = new StaffApiTestHost(handler);
        var page = CreateTransferPage(host, fixture);
        page.LocationEntry = "tampered-token";

        Assert.IsType<BadRequestObjectResult>(await page.OnGetAsync());
        Assert.Empty(handler.Methods);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    public async Task Should_ReportLocationActionsFailureFirst_When_TransferReadsFailTogether(HttpStatusCode actionsStatus,
        HttpStatusCode reviewStatus, Type expected)
    {
        var fixture = CreateTransferFixture();
        using var handler = new GatedHandler(2, request =>
            request.RequestUri!.AbsolutePath == $"/coverage/locations/{fixture.LocationId}/page/actions"
                ? new(actionsStatus)
                : new HttpResponseMessage(reviewStatus));
        using var host = new StaffApiTestHost(handler);
        var page = CreateTransferPage(host, fixture);

        IActionResult result = await page.OnGetAsync();

        Assert.IsType(expected, result);
        Assert.Equal(2, handler.Tokens.Count);
    }

    [Fact]
    public async Task Should_ReportCoverageConflictBeforeReviewFailure_When_TransferLocationEntryIsStale()
    {
        var fixture = CreateTransferFixture();
        var staleActions = fixture.Actions with { SourceAssignmentId = Guid.NewGuid() };
        using var handler = new GatedHandler(2, request =>
            request.RequestUri!.AbsolutePath == $"/coverage/locations/{fixture.LocationId}/page/actions"
                ? Json(HttpStatusCode.OK, staleActions)
                : new(HttpStatusCode.ServiceUnavailable));
        using var host = new StaffApiTestHost(handler);
        var page = CreateTransferPage(host, fixture);

        var result = Assert.IsType<ObjectResult>(await page.OnGetAsync());
        Assert.Equal(409, result.StatusCode);
        Assert.Equal(2, handler.Tokens.Count);
    }

    [Theory]
    [InlineData("Customers/Detail GET", 2, 0.85)]
    [InlineData("Customers/Detail POST", 3, 0.55)]
    [InlineData("Tiers/Detail GET (Find)", 2, 0.75)]
    [InlineData("Contacts/Create GET", 2, 0.75)]
    [InlineData("ReferenceData/Index Confirm GET", 2, 0.75)]
    [InlineData("Coverage/Transfer GET (LocationEntry)", 2, 0.75)]
    public async Task Should_ReduceWallClockLatencyWithSimulatedApiDelay_When_LoadingParallelizedPages(
        string workflow, int expectedMaxConcurrent, double maxWallToCumulativeRatio)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(120);
        var sw = new Stopwatch();
        int maxConcurrent;
        int totalCalls;
        TimeSpan handlerWallClock;
        TimeSpan cumulativeCallDuration;

        switch (workflow)
        {
            case "Customers/Detail GET":
            {
                Guid customerId = Guid.NewGuid();
                Guid tierId = Guid.NewGuid();
                using var handler = new DelayedHandler(delay, request =>
                {
                    string path = request.RequestUri!.AbsolutePath;
                    if (path == $"/directory/customers/{customerId}") return Json(HttpStatusCode.OK, SampleCustomer(customerId));
                    if (path == $"/pricing/customers/{customerId}/tiers") return Json(HttpStatusCode.OK, SampleCustomerTiers(customerId, tierId));
                    return Json(HttpStatusCode.OK, SamplePriceSample());
                });
                using var host = new StaffApiTestHost(handler);
                var page = new CustomerDetailModel(host.CreateDirectoryClient(), host.CreateCatalogueClient()) { PageContext = Context(host) };
                sw.Start();
                Assert.IsType<PageResult>(await page.OnGetAsync(customerId));
                sw.Stop();
                (maxConcurrent, totalCalls, handlerWallClock, cumulativeCallDuration) = (handler.MaxConcurrent, handler.TotalCalls, handler.WallClockDuration, handler.TotalCallDuration);
                break;
            }
            case "Customers/Detail POST":
            {
                Guid customerId = Guid.NewGuid();
                Guid tierId = Guid.NewGuid();
                using var handler = new DelayedHandler(delay, request =>
                {
                    string path = request.RequestUri!.AbsolutePath;
                    if (path == $"/directory/customers/{customerId}") return Json(HttpStatusCode.OK, SampleCustomer(customerId));
                    if (path == $"/pricing/customers/{customerId}/tiers") return Json(HttpStatusCode.OK, SampleCustomerTiers(customerId, tierId));
                    return Json(HttpStatusCode.OK, SamplePriceSample());
                });
                using var host = new StaffApiTestHost(handler);
                var page = new CustomerDetailModel(host.CreateDirectoryClient(), host.CreateCatalogueClient())
                {
                    PageContext = Context(host),
                    TierIds = [tierId]
                };
                sw.Start();
                Assert.IsType<PageResult>(await page.OnPostSampleAsync(customerId));
                sw.Stop();
                (maxConcurrent, totalCalls, handlerWallClock, cumulativeCallDuration) = (handler.MaxConcurrent, handler.TotalCalls, handler.WallClockDuration, handler.TotalCallDuration);
                break;
            }
            case "Tiers/Detail GET (Find)":
            {
                Guid tierId = Guid.NewGuid();
                using var handler = new DelayedHandler(delay, request =>
                    request.RequestUri!.AbsolutePath == $"/pricing/tiers/{tierId}"
                        ? Json(HttpStatusCode.OK, SamplePriceTier(tierId))
                        : Json(HttpStatusCode.OK, SampleProductSearch()));
                using var host = new StaffApiTestHost(handler);
                var page = new TierDetailModel(host.CreateCatalogueClient()) { PageContext = Context(host), Find = "Tea" };
                sw.Start();
                Assert.IsType<PageResult>(await page.OnGetAsync(tierId));
                sw.Stop();
                (maxConcurrent, totalCalls, handlerWallClock, cumulativeCallDuration) = (handler.MaxConcurrent, handler.TotalCalls, handler.WallClockDuration, handler.TotalCallDuration);
                break;
            }
            case "Contacts/Create GET":
            {
                using var handler = new DelayedHandler(delay, request =>
                    request.RequestUri!.AbsolutePath == "/directory/contacts/location-choices"
                        ? Json(HttpStatusCode.OK, Array.Empty<ContactLocationChoice>())
                        : Json(HttpStatusCode.OK, Array.Empty<DirectoryTypeChoice>()));
                using var host = new StaffApiTestHost(handler);
                var page = new ContactCreateModel(host.CreateDirectoryClient()) { PageContext = Context(host) };
                sw.Start();
                Assert.IsType<PageResult>(await page.OnGetAsync(null));
                sw.Stop();
                (maxConcurrent, totalCalls, handlerWallClock, cumulativeCallDuration) = (handler.MaxConcurrent, handler.TotalCalls, handler.WallClockDuration, handler.TotalCallDuration);
                break;
            }
            case "ReferenceData/Index Confirm GET":
            {
                Guid itemId = Guid.NewGuid();
                string listKey = ReferenceListKeys.Brands;
                using var handler = new DelayedHandler(delay, request =>
                    request.RequestUri!.AbsolutePath == $"/catalogue/reference-data/{listKey}/{itemId}"
                        ? Json(HttpStatusCode.OK, SampleReferenceItem(itemId))
                        : Json(HttpStatusCode.OK, SampleReferenceList(listKey, itemId)));
                using var host = new StaffApiTestHost(handler);
                var page = new ReferenceDataIndexModel(host.CreateCatalogueClient(), host.CreateDirectoryClient())
                {
                    PageContext = Context(host),
                    ListKey = listKey
                };
                sw.Start();
                Assert.IsType<PageResult>(await page.OnGetConfirmAsync(itemId));
                sw.Stop();
                (maxConcurrent, totalCalls, handlerWallClock, cumulativeCallDuration) = (handler.MaxConcurrent, handler.TotalCalls, handler.WallClockDuration, handler.TotalCallDuration);
                break;
            }
            case "Coverage/Transfer GET (LocationEntry)":
            {
                var fixture = CreateTransferFixture();
                using var handler = new DelayedHandler(delay, request =>
                    request.RequestUri!.AbsolutePath == $"/coverage/locations/{fixture.LocationId}/page/actions"
                        ? Json(HttpStatusCode.OK, fixture.Actions)
                        : Json(HttpStatusCode.OK, fixture.Review));
                using var host = new StaffApiTestHost(handler);
                var page = CreateTransferPage(host, fixture);
                sw.Start();
                Assert.IsType<PageResult>(await page.OnGetAsync());
                sw.Stop();
                (maxConcurrent, totalCalls, handlerWallClock, cumulativeCallDuration) = (handler.MaxConcurrent, handler.TotalCalls, handler.WallClockDuration, handler.TotalCallDuration);
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(workflow));
        }

        TimeSpan wallClock = handlerWallClock;
        double ratio = wallClock.TotalMilliseconds / cumulativeCallDuration.TotalMilliseconds;
        output.WriteLine($"{workflow}: page={sw.ElapsedMilliseconds} ms, apiWall={wallClock.TotalMilliseconds:0} ms, cumulative={cumulativeCallDuration.TotalMilliseconds:0} ms, ratio={ratio:0.00} (max concurrent: {maxConcurrent}, calls: {totalCalls})");
        Assert.Equal(expectedMaxConcurrent, maxConcurrent);
        Assert.True(ratio < maxWallToCumulativeRatio,
            $"Expected {workflow} wall/cumulative ratio under {maxWallToCumulativeRatio:0.00}, got {ratio:0.00} (apiWall={wallClock.TotalMilliseconds:0}ms, cumulative={cumulativeCallDuration.TotalMilliseconds:0}ms)");
    }

    private static PageContext Context(StaffApiTestHost host) => new() { HttpContext = host.HttpContextAccessor.HttpContext! };

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T value) => new(status) { Content = JsonContent.Create(value) };

    private static CustomerDetails SampleCustomer(Guid customerId)
    {
        var town = new TownChoice(Guid.NewGuid(), "Rathdrum", Guid.NewGuid(), "Wicklow", Guid.NewGuid(), "Leinster", "Rathdrum, Wicklow", false, false, false, null, null);
        var location = new LocationSummary(Guid.NewGuid(), "Main Shop", town, "A67 X123", "v1");
        return new(customerId, "Murphy Group", "v1", [location]);
    }

    private static CustomerTiersDetails SampleCustomerTiers(Guid customerId, Guid tierId) =>
        new(customerId, [tierId], [new PriceTierListItem(tierId, "Wholesale", 10, 0, PriceTierShapes.Percentage)]);

    private static CustomerPriceSample SamplePriceSample() =>
        new([new CustomerPriceSampleRow(Guid.NewGuid(), "TEA-1", "Irish Tea", "Each", 1m, 10m, 9m, "Wholesale")], [], 0);

    private static PriceTierDetails SamplePriceTier(Guid tierId) =>
        new(tierId, "Wholesale", 10, [], PriceTierShapes.Percentage);

    private static ProductSearchResponse SampleProductSearch() =>
        new([new ProductSearchItem(Guid.NewGuid(), "TEA-1", "Irish Tea", [new(Guid.NewGuid(), "Drinks")], null, "Active", "Each", null)],
            [], [], 1, 1, 20);

    private static ReferenceListItem SampleReferenceItem(Guid itemId) =>
        new(itemId, "Barry's", false, new([]), null, "v1");

    private static ReferenceListViewModel SampleReferenceList(string listKey, Guid itemId) =>
        new(new(listKey, listKey, listKey, []), [], [SampleReferenceItem(itemId)], 0, false);

    private sealed record TransferFixture(
        Guid LocationId,
        Guid AssignmentId,
        IDataProtectionProvider Protection,
        ClaimsPrincipal Actor,
        string Token,
        LocationCoverageActions Actions,
        TransferReview Review);

    private static TransferFixture CreateTransferFixture()
    {
        Guid locationId = Guid.NewGuid();
        Guid townId = Guid.NewGuid();
        Guid assignmentId = Guid.NewGuid();
        var source = new TerritoryTarget(TerritoryLevel.Town, townId);
        var owner = new ImpactOwnerDetails(new("colm", "Colm"), source, "Rathdrum");
        var location = new LocationCoveragePage(locationId, "Murphy's Pharmacy", townId, "Rathdrum", owner, 0);
        var actions = new LocationCoverageActions(location, assignmentId, 1, false, true, true);
        var protection = new EphemeralDataProtectionProvider();
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "niamh")], "Test"));
        string token = LocationChangeContext.Issue(protection, actor, actions, "Source");
        var review = new TransferReview(
            new("colm", "Colm"),
            [new("aoife", "Aoife")],
            [new TransferScope(new(assignmentId, source), "Rathdrum", false, 1, null, [], "Wicklow")]);
        return new(locationId, assignmentId, protection, actor, token, actions, review);
    }

    private static TransferModel CreateTransferPage(StaffApiTestHost host, TransferFixture fixture)
    {
        host.HttpContextAccessor.HttpContext!.User = fixture.Actor;
        return new TransferModel(host.CreateCoverageClient(), fixture.Protection)
        {
            PageContext = Context(host),
            RepSubject = "colm",
            ReceivingRepSubject = "aoife",
            Pull = true,
            PullAssignmentId = fixture.AssignmentId,
            LocationEntry = fixture.Token
        };
    }

    /// <summary>Answers no request until the expected number have arrived, so reads made one after another time out instead
    /// of passing.</summary>
    private sealed class GatedHandler(int expected, Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<string?> _tokens = new();

        public IReadOnlyList<string?> Tokens => [.. _tokens];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _tokens.Enqueue(request.Headers.Authorization?.Parameter);
            if (_tokens.Count >= expected) _allArrived.TrySetResult();
            await _allArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            return reply(request);
        }
    }

    /// <summary>Simulates a fixed per-call API delay and tracks peak concurrency and cumulative call duration for latency verification.</summary>
    private sealed class DelayedHandler(TimeSpan delay, Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        private int _inFlight;
        private int _maxConcurrent;
        private int _totalCalls;
        private long _totalTicks;
        private long _firstStartTimestamp;
        private long _lastEndTimestamp;

        public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);
        public int TotalCalls => Volatile.Read(ref _totalCalls);
        public TimeSpan TotalCallDuration => TimeSpan.FromTicks(Volatile.Read(ref _totalTicks));
        public TimeSpan WallClockDuration => Stopwatch.GetElapsedTime(Volatile.Read(ref _firstStartTimestamp), Volatile.Read(ref _lastEndTimestamp));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            long start = Stopwatch.GetTimestamp();
            Interlocked.CompareExchange(ref _firstStartTimestamp, start, 0);
            Interlocked.Increment(ref _totalCalls);
            int current = Interlocked.Increment(ref _inFlight);
            while (true)
            {
                int observed = Volatile.Read(ref _maxConcurrent);
                if (current <= observed || Interlocked.CompareExchange(ref _maxConcurrent, current, observed) == observed) break;
            }
            try
            {
                await Task.Delay(delay, cancellationToken);
                return reply(request);
            }
            finally
            {
                long end = Stopwatch.GetTimestamp();
                while (true)
                {
                    long observed = Volatile.Read(ref _lastEndTimestamp);
                    if (end <= observed || Interlocked.CompareExchange(ref _lastEndTimestamp, end, observed) == observed) break;
                }
                Interlocked.Add(ref _totalTicks, Stopwatch.GetElapsedTime(start, end).Ticks);
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }
}
