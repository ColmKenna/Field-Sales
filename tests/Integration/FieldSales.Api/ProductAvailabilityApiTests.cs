using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Directory.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>WI-076 agreed scenarios (T-8.1.1, US-008b S1–S4, S6): head office sets a product Temporarily Unavailable with or without an
/// Expected Back date, moves the date, and returns it to Active. The API's clock reads 1 October 2026 in Dublin.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Catalogue")]
public sealed class ProductAvailabilityApiTests(TabletSnapshotFixture fixture) : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private static readonly DateOnly Oct25 = new(2026, 10, 25), Nov8 = new(2026, 11, 8);
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync() { await _app.ResetAsync(); _initialized = true; }
    public async Task DisposeAsync() { if (_initialized) await _app.ResetAsync(); }

    private HttpClient HeadOffice() => _app.ClientAs("niamh", [BusinessRoles.HeadOfficeUser]);

    [Fact]
    public async Task Should_KeepUnavailableProductsInTheMorningSnapshot_WithTheirStateAndExpectedBack()
    {
        Guid product = await Spf30Async();
        using HttpClient client = HeadOffice();
        await SavedAsync(client, product, ProductAvailabilityState.TemporarilyUnavailable, Oct25);
        var temporary = await _app.SyncAsync("colm");
        Assert.Equal("1.9", temporary.Manifest.Version);
        var lotion = temporary.Products.Single(p => p.Id == product);
        Assert.Equal(ProductAvailabilityState.TemporarilyUnavailable, lotion.AvailabilityState);
        Assert.Equal(Oct25, lotion.ExpectedBack);

        using HttpResponseMessage response = await RetireAsync(client, product, await PreviewAsync(client, product));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var retired = (await _app.SyncAsync("colm")).Products.Single(p => p.Id == product);
        Assert.Equal(ProductAvailabilityState.Unavailable, retired.AvailabilityState);
        Assert.Null(retired.ExpectedBack);
    }

    private static async Task<RetirementPreview> PreviewAsync(HttpClient client, Guid product) =>
        (await client.GetFromJsonAsync<RetirementPreview>($"/catalogue/products/{product}/retirement-impact"))!;

    private static Task<HttpResponseMessage> RetireAsync(HttpClient client, Guid product, RetirementPreview preview, bool confirmed = true) =>
        client.PostAsJsonAsync($"/catalogue/products/{product}/retirement", new ConfirmRetirementRequest(preview.PreviewProof, confirmed));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_RetireOnlyOnConfirmationAndAllowReinstatement_When_ActiveOrTemporarilyUnavailable(bool temporary)
    {
        Guid product = await Spf30Async();
        using HttpClient client = HeadOffice();
        if (temporary) await SavedAsync(client, product, ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        RetirementPreview preview = await PreviewAsync(client, product);
        Assert.Equal((0, 0, 0, 30), (preview.StockedLocations, preview.RecentOrders, preview.OpenOrders, preview.WindowDays));
        using HttpResponseMessage unconfirmed = await RetireAsync(client, product, preview, confirmed: false);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        Assert.Equal(temporary ? ProductAvailabilityState.TemporarilyUnavailable : ProductAvailabilityState.Active,
            (await DetailsAsync(client, product)).Availability!.State);

        using HttpResponseMessage response = await RetireAsync(client, product, preview);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        ProductAvailabilityItem retired = (await DetailsAsync(client, product)).Availability!;
        Assert.Equal(ProductAvailabilityState.Unavailable, retired.State);
        Assert.False(retired.IsOrderable);
        Assert.Null(retired.ExpectedBack);
        Assert.Equal("Unavailable - retired", retired.Label);
        Assert.NotNull(retired.ChangedUtc);
        Assert.NotNull(retired.ChangedBy);

        await SavedAsync(client, product, ProductAvailabilityState.Active, null, ProductAvailabilityState.Unavailable);
        Assert.True((await DetailsAsync(client, product)).Availability!.IsOrderable);
    }

    [Fact]
    public async Task Should_RequireANewReview_When_AvailabilityOrOpenOrdersChange()
    {
        Guid product = await Spf30Async();
        using HttpClient client = HeadOffice();
        RetirementPreview preview = await PreviewAsync(client, product);
        await SavedAsync(client, product, ProductAvailabilityState.TemporarilyUnavailable, Oct25);
        using HttpResponseMessage stale = await RetireAsync(client, product, preview);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        RetirementPreview temporary = await PreviewAsync(client, product);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        TabletOrder order = OrderingTestSupport.Order(Guid.NewGuid());
        order = order with { Lines = [order.Lines[0] with { ProductId = product }] };
        await OrderingTestSupport.ReceiveAsync(db, order.Id, order: order);
        using HttpResponseMessage changed = await RetireAsync(client, product, temporary);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal(Oct25, (await DetailsAsync(client, product)).Availability!.ExpectedBack);
        RetirementPreview reviewed = await PreviewAsync(client, product);
        Assert.Equal(1, reviewed.OpenOrders);
        using HttpResponseMessage retired = await RetireAsync(client, product, reviewed);
        Assert.Equal(HttpStatusCode.NoContent, retired.StatusCode);
        Assert.Equal(OrderLifecycleStatus.Pending, (await db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id)).Status);
    }

    [Fact]
    public async Task Should_RestrictReviewAndConfirmationToTheAuthorisedReviewer()
    {
        Guid product = await Spf30Async();
        using HttpClient rep = _app.ClientAs("colm", [BusinessRoles.FieldSalesperson]);
        using HttpClient client = HeadOffice();
        using HttpClient other = _app.ClientAs("aoife", [BusinessRoles.HeadOfficeUser]);
        RetirementPreview preview = await PreviewAsync(client, product);
        using HttpResponseMessage read = await rep.GetAsync($"/catalogue/products/{product}/retirement-impact");
        using HttpResponseMessage denied = await RetireAsync(rep, product, preview);
        using HttpResponseMessage wrongActor = await RetireAsync(other, product, preview);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongActor.StatusCode);
        Assert.True((await DetailsAsync(client, product)).Availability!.IsOrderable);
    }

    private async Task<Guid> Spf30Async() =>
        await _app.ProductAsync("SUN-0342", "SPF30 Sun Lotion 200ml", (await _app.CategoryAsync("Suncare")).Id, price: 9.99m);

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid product, ProductAvailabilityState? state, DateOnly? back,
        ProductAvailabilityState? current = ProductAvailabilityState.Active, DateOnly? currentBack = null) =>
        client.PutAsJsonAsync($"/catalogue/products/{product}/availability", new SetProductAvailabilityRequest(state, back, current, currentBack));

    private static async Task SavedAsync(HttpClient client, Guid product, ProductAvailabilityState state, DateOnly? back,
        ProductAvailabilityState current = ProductAvailabilityState.Active, DateOnly? currentBack = null)
    {
        using HttpResponseMessage response = await PutAsync(client, product, state, back, current, currentBack);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<ProductDetails> DetailsAsync(HttpClient client, Guid product) =>
        (await client.GetFromJsonAsync<ProductDetails>($"/catalogue/products/{product}"))!;

    private static async Task<Dictionary<string, string[]>> ErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<FieldSales.Catalogue.Contracts.ProductValidationErrors>())!.Errors;
    }

    [Fact] // Scenario 1 (S1)
    public async Task Should_BeUnorderableAndReadBackInStockAround25October_When_SPF30IsSetTemporarilyUnavailableExpectedBack25Oct2026()
    {
        Guid spf30 = await Spf30Async();
        _app.Staff.Name("niamh", "Niamh Byrne");
        using HttpClient client = HeadOffice();

        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        ProductAvailabilityItem availability = (await DetailsAsync(client, spf30)).Availability!;
        Assert.Equal((ProductAvailabilityState.TemporarilyUnavailable, (DateOnly?)Oct25, false, "Back in stock around 25 October"),
            (availability.State, availability.ExpectedBack, availability.IsOrderable, availability.Label));
        Assert.Equal((_app.Clock.GetUtcNow(), "Niamh Byrne"), (availability.ChangedUtc, availability.ChangedBy)); // D7
    }

    [Fact] // Scenario 2 (S2)
    public async Task Should_ReadTemporarilyOutOfStock_When_SetWithNoDate()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();

        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, null);

        ProductAvailabilityItem availability = (await DetailsAsync(client, spf30)).Availability!;
        Assert.Equal((false, "Temporarily out of stock", (DateOnly?)null), (availability.IsOrderable, availability.Label, availability.ExpectedBack));
    }

    [Fact] // Scenario 3 (S3)
    public async Task Should_ShowTheNewDateAndChangeNothingElse_When_TheDateMovesTo8Nov2026()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();
        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);
        ProductDetails before = await DetailsAsync(client, spf30);

        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Nov8,
            ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        ProductDetails after = await DetailsAsync(client, spf30);
        Assert.Equal("Back in stock around 8 November", after.Availability!.Label);
        Assert.Equal((before.Product, before.CurrentPrice), (after.Product, after.CurrentPrice));
        Assert.Equal(before.PriceHistory, after.PriceHistory);
    }

    [Fact] // Scenario 4 (S4, D4)
    public async Task Should_BeOrderableWithItsPriceUnchanged_When_ReturnedToActive()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();
        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        await SavedAsync(client, spf30, ProductAvailabilityState.Active, null, ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        ProductDetails details = await DetailsAsync(client, spf30);
        Assert.Equal((ProductAvailabilityState.Active, (DateOnly?)null, true, "Active"),
            (details.Availability!.State, details.Availability.ExpectedBack, details.Availability.IsOrderable, details.Availability.Label));
        Assert.Equal(9.99m, details.CurrentPrice!.Amount);
    }

    [Fact] // Scenario 6 (criterion 5)
    public async Task Should_ShowTheStateInProductSearch_When_AProductIsTemporarilyUnavailable()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();
        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        FieldSales.Catalogue.Contracts.ProductSearchResponse found = (await client.GetFromJsonAsync<FieldSales.Catalogue.Contracts.ProductSearchResponse>("/catalogue/products/search?query=SPF30"))!;

        Assert.Equal("Back in stock around 25 October", Assert.Single(found.Items).State);
    }

    [Fact] // Scenario 7 (D3)
    public async Task Should_RefuseAnExpectedBackBeforeToday_When_Saved()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();

        using HttpResponseMessage response = await PutAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 9, 30));

        Assert.Equal(["Choose today or a later date."], (await ErrorsAsync(response))["ExpectedBack"]);
        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, new DateOnly(2026, 10, 1)); // Today is fine.
    }

    [Fact] // Scenario 8 (MI-14)
    public async Task Should_KeepThePassedDateAndChangeNothing_When_ExpectedBackPasses()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();
        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        _app.Clock.UtcNow = new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero);

        ProductAvailabilityItem availability = (await DetailsAsync(client, spf30)).Availability!;
        Assert.Equal((ProductAvailabilityState.TemporarilyUnavailable, false, "Back in stock around 25 October"),
            (availability.State, availability.IsOrderable, availability.Label));
    }

    [Theory] // Scenario 9
    [InlineData(ProductAvailabilityState.Active, "2026-10-25", "ExpectedBack", "An expected-back date applies only when the product is temporarily unavailable.")]
    [InlineData(ProductAvailabilityState.Unavailable, null, "State", "Choose Active or Temporarily unavailable.")]
    [InlineData(ProductAvailabilityState.Discontinuing, null, "State", "Choose Active or Temporarily unavailable.")]
    [InlineData(ProductAvailabilityState.RunOut, null, "State", "Choose Active or Temporarily unavailable.")]
    [InlineData(null, null, "State", "Choose Active or Temporarily unavailable.")]
    public async Task Should_RefuseADateWhenActiveAndStatesNotYetOffered(ProductAvailabilityState? state, string? back, string field, string error)
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();

        using HttpResponseMessage response = await PutAsync(client, spf30, state, back is null ? null : DateOnly.Parse(back));

        Assert.Equal([error], (await ErrorsAsync(response))[field]);
        Assert.Equal(ProductAvailabilityState.Active, (await DetailsAsync(client, spf30)).Availability!.State);
    }

    [Fact] // Scenario 11 (D8)
    public async Task Should_RefuseTheSave_When_AvailabilityChangedSinceThePanelOpened()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient client = HeadOffice();
        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25); // Someone else, meanwhile.

        // Opened when it was Active: returning it to Active would undo the other change unseen.
        using HttpResponseMessage response = await PutAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Nov8);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Availability changed since you opened this. Check it and save again.",
            (await response.Content.ReadFromJsonAsync<ProductSaveError>())!.Error);
        Assert.Equal(Oct25, (await DetailsAsync(client, spf30)).Availability!.ExpectedBack);
        using HttpResponseMessage missing = await PutAsync(client, Guid.NewGuid(), ProductAvailabilityState.Active, null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact] // Scenario 12 (S6, D6): pins that a captured line still comes in
    public async Task Should_StillReceiveAnOrderLine_When_ItsProductIsTemporarilyUnavailable()
    {
        Guid spf30 = await Spf30Async();
        Geography places = await _app.SeedGeographyAsync();
        Guid murphys = await _app.CustomerAsync("Murphy's Pharmacy", places.Arklow.Id);
        await _app.AssignAsync("colm", TerritoryLevel.Town, places.Arklow.Id);
        using HttpClient client = HeadOffice();
        await SavedAsync(client, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);
        OrderSnapshotRef morning = new("1.7", new DateTimeOffset(2026, 9, 30, 6, 30, 0, TimeSpan.Zero));
        Guid id = Guid.NewGuid();
        TabletOrder order = new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, murphys, murphys, "colm",
            new DateOnly(2026, 9, 30), null, morning,
            [new OrderLine(Guid.NewGuid(), spf30, "SUN-0342", "SPF30 Sun Lotion 200ml", 36m, "Each", new OrderLinePrice(9.99m,
                OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 9.99m, true)]), morning)]);

        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        ReceiveResult result = await scope.ServiceProvider.GetRequiredService<TabletWorkReceiver>().ReceiveOrderAsync(id, "colm",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder)), CancellationToken.None);

        Assert.Equal(ReceiveOutcome.Received, result.Outcome);
    }

    [Fact] // Scenario 13
    public async Task Should_Forbid_When_ANonHeadOfficeUserSetsAvailability()
    {
        Guid spf30 = await Spf30Async();
        using HttpClient rep = _app.ClientAs("colm", [BusinessRoles.FieldSalesperson]);

        using HttpResponseMessage response = await PutAsync(rep, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact] // Fix: a save that changes nothing used to restamp who changed it and when.
    public async Task Should_KeepWhoLastChangedIt_When_TheSameAvailabilityIsSavedAgain()
    {
        Guid spf30 = await Spf30Async();
        Guid untouched = await _app.ProductAsync("HAND-75", "Hand Cream 75ml", (await _app.CategoryAsync("Hands")).Id, price: 4.00m);
        _app.Staff.Name("niamh", "Niamh Byrne");
        using HttpClient niamh = HeadOffice();
        await SavedAsync(niamh, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25);
        DateTimeOffset changed = _app.Clock.GetUtcNow();
        _app.Clock.UtcNow = changed.AddHours(2);
        using HttpClient aoife = _app.ClientAs("aoife", [BusinessRoles.HeadOfficeUser]);

        await SavedAsync(aoife, spf30, ProductAvailabilityState.TemporarilyUnavailable, Oct25,
            ProductAvailabilityState.TemporarilyUnavailable, Oct25);
        await SavedAsync(aoife, untouched, ProductAvailabilityState.Active, null);
        using HttpResponseMessage drifted = await PutAsync(aoife, spf30, ProductAvailabilityState.Active, null);
        using HttpResponseMessage missing = await PutAsync(aoife, Guid.NewGuid(), ProductAvailabilityState.Active, null);

        ProductAvailabilityItem saved = (await DetailsAsync(aoife, spf30)).Availability!;
        ProductAvailabilityItem never = (await DetailsAsync(aoife, untouched)).Availability!;
        Assert.Equal((ProductAvailabilityState.TemporarilyUnavailable, (DateOnly?)Oct25, (DateTimeOffset?)changed, "Niamh Byrne"),
            (saved.State, saved.ExpectedBack, saved.ChangedUtc, saved.ChangedBy));
        Assert.Equal((ProductAvailabilityState.Active, (DateTimeOffset?)null, (string?)null), (never.State, never.ChangedUtc, never.ChangedBy));
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.NotFound), (drifted.StatusCode, missing.StatusCode));
    }

    [Fact] // Fix: a caller with no staff subject used to fail the save with a database error.
    public async Task Should_ForbidWithoutSaving_When_TheCallerHasNoStaffSubject()
    {
        Guid spf30 = await Spf30Async();
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        CatalogueDbContext db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();

        foreach (ClaimsPrincipal caller in new[] { new ClaimsPrincipal(new ClaimsIdentity("Bearer")),
                     new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "  ")], "Bearer")) })
        {
            IResult result = await ProductAvailabilityEndpoint.SetAsync(spf30,
                new SetProductAvailabilityRequest(ProductAvailabilityState.TemporarilyUnavailable, Oct25, ProductAvailabilityState.Active, null),
                caller, db, _app.Clock, CancellationToken.None);
            Assert.IsType<ForbidHttpResult>(result);
        }
        Assert.Equal(ProductAvailabilityState.Active, (await db.Products.AsNoTracking().SingleAsync(product => product.Id == spf30)).AvailabilityState);
    }
}
