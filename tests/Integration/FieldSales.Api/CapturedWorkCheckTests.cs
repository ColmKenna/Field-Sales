using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Globalization;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Coverage;
using FieldSales.Api.Directory;
using FieldSales.Api.Ordering;
using FieldSales.Api.Pricing;
using FieldSales.Api.TabletSync;
using FieldSales.Calls.Contracts;
using FieldSales.Directory.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

// Upload snapshot check: work is judged against the snapshot it was captured with, as it was served to the rep. A Location
// or product that snapshot didn't hold is refused; a price it couldn't have produced is received but held. What changed after
// the snapshot never refuses work (BR-NEW-006).
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "TabletSync")]
public sealed class CapturedWorkCheckTests(TabletSnapshotFixture fixture) : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        await _app.ResetAsync();
        _app.JudgeCapturedWork = true;
        _initialized = true;
    }

    public Task DisposeAsync() => _initialized ? _app.ResetAsync() : Task.CompletedTask;

    // colm covers Arklow (Hickey's); aoife covers Gorey (Murphy's). Sun lotion is on general sale at €12.50; the prescription
    // cream is restricted to a group colm doesn't hold.
    private sealed record World(Guid Hickeys, Guid Murphys, TerritoryAssignment ColmsTown, Guid SunLotion, Guid Restricted);

    private async Task<World> WorldAsync()
    {
        Geography places = await _app.SeedGeographyAsync();
        Guid hickeys = await _app.CustomerAsync("Hickey's Arklow", places.Arklow.Id);
        Guid murphys = await _app.CustomerAsync("Murphy's Gorey", places.Gorey.Id);
        TerritoryAssignment colms = await _app.AssignAsync("colm", TerritoryLevel.Town, places.Arklow.Id);
        await _app.AssignAsync("aoife", TerritoryLevel.Town, places.Gorey.Id);
        Category suncare = await _app.CategoryAsync("Suncare");
        RestrictionGroup pharmacy = await _app.RestrictionGroupAsync("Pharmacy-only medicines");
        return new(hickeys, murphys, colms, await _app.ProductAsync("SUN-030", "SPF30 Sun Lotion 200ml", suncare.Id, price: 12.50m),
            await _app.ProductAsync("RX-CREAM", "Prescription cream", suncare.Id, group: pharmacy, price: 9.00m));
    }

    [Fact]
    public async Task Should_ReceiveTheOrderAsPending_When_ItsShopProductAndPriceCameFromTheRepsSnapshot()
    {
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Hickeys, world.SunLotion, 12.50m);

        using HttpResponseMessage response = await UploadAsync(order);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(OrderLifecycleStatus.Pending, (await OrderAsync(order.Id)).Status);
    }

    [Fact]
    public async Task Should_RefuseTheOrderAndTheCall_When_TheShopIsAnotherRepsAndNeverInTheSnapshot()
    {
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Murphys, world.SunLotion, 12.50m);
        TabletCall call = Call(morning, world.Murphys);

        using HttpResponseMessage orderResponse = await UploadAsync(order);
        using HttpResponseMessage callResponse = await UploadAsync(call);

        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (orderResponse.StatusCode, await FaultAsync(orderResponse)));
        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (callResponse.StatusCode, await FaultAsync(callResponse)));
        Assert.Equal(0, await ReceivedCountAsync());
    }

    [Fact]
    public async Task Should_RefuseTheOrder_When_ItNamesAProductTheRepsSnapshotWithheld()
    {
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        Assert.DoesNotContain(morning.Products, product => product.Id == world.Restricted);
        TabletOrder order = Order(morning, world.Hickeys, world.Restricted, 9.00m);

        using HttpResponseMessage response = await UploadAsync(order);

        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (response.StatusCode, await FaultAsync(response)));
        Assert.Equal(0, await ReceivedCountAsync());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1.00")]
    public async Task Should_ReceiveButHoldTheOrder_When_APriceIsOneTheSnapshotNeverOffered(string offered)
    {
        decimal price = decimal.Parse(offered, CultureInfo.InvariantCulture);
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Hickeys, world.SunLotion, price);

        using HttpResponseMessage response = await UploadAsync(order);

        // Received, so the rep's tablet stops sending it; held, so the cut-off never releases it to the warehouse unseen.
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        ReceivedOrder held = await OrderAsync(order.Id);
        Assert.Equal((OrderLifecycleStatus.Held, ReceivedOrder.ReceiveCheckActor), (held.Status, held.HeldBy));
        Assert.Contains("SUN-030", held.HoldNote);
        OrderLifecycleEvent[] steps = await LifecycleAsync(order.Id);
        Assert.Equal([(null, OrderLifecycleStatus.Pending, OrderLifecycleCause.TabletUpload),
                (OrderLifecycleStatus.Pending, OrderLifecycleStatus.Held, OrderLifecycleCause.ReceiveCheck)],
            steps.Select(step => (step.FromStatus, step.ToStatus, step.Cause)).ToArray());
    }

    [Fact]
    public async Task Should_ReceiveTheOrderAsPending_When_ItsPriceIsTheCustomersTierPrice()
    {
        World world = await WorldAsync();
        await HoldTierAsync(world.Hickeys, PriceTier.CreatePercentage("Tier B", 8m));
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Hickeys, world.SunLotion, 11.50m);

        using HttpResponseMessage response = await UploadAsync(order);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(OrderLifecycleStatus.Pending, (await OrderAsync(order.Id)).Status);
    }

    [Theory]
    [InlineData("30", "11.00", OrderLifecycleStatus.Pending)] // 12+ reached; kept when more was added (WI-064 D6)
    [InlineData("30", "10.00", OrderLifecycleStatus.Pending)] // 24+ reached
    [InlineData("6", "11.00", OrderLifecycleStatus.Held)] // no break reached
    public async Task Should_JudgeABreakPriceByTheQuantity_When_TheProductHasQuantityBreaks(string quantity, string price,
        OrderLifecycleStatus expected)
    {
        World world = await WorldAsync();
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            CatalogueDbContext catalogue = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            Product product = await catalogue.Products.Include(row => row.QuantityBreaks).SingleAsync(row => row.Id == world.SunLotion);
            product.SetQuantityBreaks([new QuantityBreakInput(12m, 11.00m), new QuantityBreakInput(24m, 10.00m)]);
            await catalogue.SaveChangesAsync();
        }
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Hickeys, world.SunLotion, decimal.Parse(price, CultureInfo.InvariantCulture),
            decimal.Parse(quantity, CultureInfo.InvariantCulture));

        using HttpResponseMessage response = await UploadAsync(order);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expected, (await OrderAsync(order.Id)).Status);
    }

    [Fact]
    public async Task Should_ReceiveTheOrderAsPending_When_ItsPriceIsTheCustomersPriceListPrice()
    {
        World world = await WorldAsync();
        PriceTier deal = PriceTier.CreatePriceList("Suncare Deal 2027");
        deal.SetOverride(world.SunLotion, TierTerm.Fixed(10.00m), new DateOnly(2026, 10, 1));
        await HoldTierAsync(world.Hickeys, deal);
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Hickeys, world.SunLotion, 10.00m);

        using HttpResponseMessage response = await UploadAsync(order);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(OrderLifecycleStatus.Pending, (await OrderAsync(order.Id)).Status);
    }

    [Fact]
    public async Task Should_ReceiveTheOrderAsPending_When_ALineCameFromALaterSnapshotThanItsOrder()
    {
        // The rep synced while the order was open, then added a product only the later snapshot held.
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        Guid lipBalm = await _app.ProductAsync("LIP-15", "Lip Balm SPF15", morning.Products[0].CategoryId, price: 3.00m);
        _app.Clock.UtcNow = TabletSnapshotApplication.SnapshotClock.Start.AddHours(1);
        TabletSnapshot afternoon = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Hickeys, lipBalm, 3.00m, lineSnapshot: afternoon);

        using HttpResponseMessage response = await UploadAsync(order);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(OrderLifecycleStatus.Pending, (await OrderAsync(order.Id)).Status);
    }

    [Fact]
    public async Task Should_ServeBothAndKeepOneRecord_When_TheRepSyncsTwiceAtTheSameInstant()
    {
        await WorldAsync();

        TabletSnapshot[] both = await Task.WhenAll(_app.SyncAsync("colm"), _app.SyncAsync("colm"));

        Assert.Equal(both[0].Manifest.BuiltUtc, both[1].Manifest.BuiltUtc);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ServedSnapshots.CountAsync());
    }

    [Fact]
    public async Task Should_StillReceiveTheWork_When_TheShopWasReassignedAfterTheSnapshot()
    {
        // BR-NEW-006: judged as captured. The shop was colm's in the snapshot he captured with, so it counts though it isn't now.
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        await _app.RemoveAssignmentAsync(world.ColmsTown.Id);
        TabletOrder order = Order(morning, world.Hickeys, world.SunLotion, 12.50m);
        TabletCall call = Call(morning, world.Hickeys);

        using HttpResponseMessage orderResponse = await UploadAsync(order);
        using HttpResponseMessage callResponse = await UploadAsync(call);

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (orderResponse.StatusCode, callResponse.StatusCode));
        Assert.Equal(OrderLifecycleStatus.Pending, (await OrderAsync(order.Id)).Status);
    }

    [Fact]
    public async Task Should_JudgeAgainstTheRepsCurrentSnapshot_When_TheNamedSnapshotWasNeverServed()
    {
        // Work captured before snapshots were recorded names one the server never kept; naming a made-up one gains nothing.
        World world = await WorldAsync();
        TabletSnapshot unrecorded = await _app.SyncAsync("colm");
        await ForgetServedSnapshotsAsync();
        TabletOrder own = Order(unrecorded, world.Hickeys, world.SunLotion, 12.50m);
        TabletOrder others = Order(unrecorded, world.Murphys, world.SunLotion, 12.50m);

        using HttpResponseMessage ownResponse = await UploadAsync(own);
        using HttpResponseMessage othersResponse = await UploadAsync(others);

        Assert.Equal(HttpStatusCode.Created, ownResponse.StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (othersResponse.StatusCode, await FaultAsync(othersResponse)));
    }

    [Fact]
    public async Task Should_RefuseBoth_When_AForgedOrderAndCallNameAnotherRepsShopARestrictedProductAndAMadeUpSnapshot()
    {
        // The security finding's proof: rep A sends, for rep B's shop, the restricted product at 0.00 and a Call marking it Low,
        // both naming a snapshot that was never served. Both were received (201) and the order reached the warehouse release.
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletSnapshot forged = morning with
        {
            Manifest = morning.Manifest with { BuiltUtc = new DateTimeOffset(2026, 9, 20, 0, 0, 0, TimeSpan.Zero) }
        };
        TabletOrder order = Order(forged, world.Murphys, world.Restricted, 0.00m);
        TabletCall call = Call(forged, world.Murphys) with
        {
            StockEntries = [new CallStockEntry(world.Restricted, "RX-CREAM", "Prescription cream", "Each", 0m, Low: true)]
        };

        using HttpResponseMessage orderResponse = await UploadAsync(order);
        using HttpResponseMessage callResponse = await UploadAsync(call);

        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (orderResponse.StatusCode, await FaultAsync(orderResponse)));
        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (callResponse.StatusCode, await FaultAsync(callResponse)));
        Assert.Equal(0, await ReceivedCountAsync());
    }

    [Fact]
    public async Task Should_HoldTheForgedOrderAtItsCutOff_When_ItWasReceivedBeforeUploadsWereChecked()
    {
        // The finding's forged order, as it arrived before the fix: received unjudged and Pending. At its cut-off it is
        // judged by the same check and held for head office, never released to the warehouse. A genuine order from the same
        // time is accepted as before.
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletSnapshot forged = morning with
        {
            Manifest = morning.Manifest with { BuiltUtc = new DateTimeOffset(2026, 9, 20, 0, 0, 0, TimeSpan.Zero) }
        };
        TabletOrder forgedOrder = Order(forged, world.Murphys, world.Restricted, 0.00m);
        TabletOrder genuine = Order(morning, world.Hickeys, world.SunLotion, 12.50m);
        _app.JudgeCapturedWork = false;
        using (HttpResponseMessage first = await UploadAsync(forgedOrder))
        using (HttpResponseMessage second = await UploadAsync(genuine))
            Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (first.StatusCode, second.StatusCode));
        _app.JudgeCapturedWork = true;
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.ExecuteUpdateAsync(set => set
                .SetProperty(order => order.ReceiveCheckedUtc, (DateTimeOffset?)null)
                .SetProperty(order => order.DueUtc, _app.Clock.GetUtcNow().AddMinutes(-1)));

        OrderAcceptanceRun run;
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
            run = await scope.ServiceProvider.GetRequiredService<OrderAcceptance>().RunAsync(CancellationToken.None);

        Assert.Equal(new OrderAcceptanceRun(0, 1, 0, 0, Held: 1), run);
        ReceivedOrder held = await OrderAsync(forgedOrder.Id);
        Assert.Equal((OrderLifecycleStatus.Held, ReceivedOrder.CutOffCheckActor), (held.Status, held.HeldBy));
        Assert.Contains("wasn't in the rep's snapshot", held.HoldNote);
        Assert.Equal(OrderLifecycleStatus.Accepted, (await OrderAsync(genuine.Id)).Status);
        await using AsyncServiceScope check = _app.Api.Services.CreateAsyncScope();
        Assert.Equal([genuine.Id], await check.ServiceProvider.GetRequiredService<OrderingDbContext>().ReleaseRequests.AsNoTracking()
            .Select(release => release.OrderId).ToArrayAsync());
    }

    [Fact]
    public async Task Should_ConfirmAlreadyReceived_When_AReceivedOrderIsResentAfterItsShopAndSnapshotAreGone()
    {
        // A lost confirmation is answered from the ledger, never judged again against what has changed since.
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder order = Order(morning, world.Hickeys, world.SunLotion, 12.50m);
        using HttpResponseMessage first = await UploadAsync(order);
        await _app.RemoveAssignmentAsync(world.ColmsTown.Id);
        await ForgetServedSnapshotsAsync();

        using HttpResponseMessage again = await UploadAsync(order);

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
    }

    [Fact]
    public async Task Should_ForgetTheRepsOlderSnapshots_When_TheyAreBeyondTheRetentionPeriod()
    {
        await WorldAsync();
        await _app.SyncAsync("colm");
        await _app.SyncAsync("aoife");
        _app.Clock.UtcNow = TabletSnapshotApplication.SnapshotClock.Start.AddDays(31);

        TabletSnapshot later = await _app.SyncAsync("colm");

        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        var kept = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ServedSnapshots.AsNoTracking()
            .OrderBy(served => served.RepSubject).Select(served => new { served.RepSubject, served.BuiltUtc }).ToArrayAsync();
        Assert.Equal([("aoife", TabletSnapshotApplication.SnapshotClock.Start), ("colm", later.Manifest.BuiltUtc)],
            kept.Select(served => (served.RepSubject, served.BuiltUtc)).ToArray());
    }

    [Theory]
    [InlineData("SKU-OTHER-EXPENSIVE", "Pallet", UploadFaults.Incomplete)]
    [InlineData("SUN-030", "Pallet", UploadFaults.Incomplete)]
    [InlineData("SUN-030", "kg", UploadFaults.NotYours)]
    [InlineData("SKU-OTHER-EXPENSIVE", "Each", UploadFaults.NotYours)]
    public async Task Should_RefuseTheOrder_When_ALineSubstitutesUnitOrProductCode(string productCode, string unit, string expectedFault)
    {
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        TabletOrder tampered = Order(morning, world.Hickeys, world.SunLotion, 12.50m, quantity: 10m,
            productCode: productCode, unit: unit);

        using HttpResponseMessage response = await UploadAsync(tampered);

        Assert.Equal((HttpStatusCode.BadRequest, expectedFault), (response.StatusCode, await FaultAsync(response)));
        Assert.Equal(0, await ReceivedCountAsync());
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Assert.Equal(0, await db.Orders.CountAsync());
        Assert.Equal(0, await db.ReleaseRequests.CountAsync());
    }

    [Fact]
    public async Task Should_ValidateProductCodeAndUnit_When_ServedSnapshotRowIsLegacyWithoutServedProducts()
    {
        World world = await WorldAsync();
        TabletSnapshot morning = await _app.SyncAsync("colm");
        await RewriteServedSnapshotAsLegacyAsync("colm", morning.Manifest.BuiltUtc);
        TabletOrder genuine = Order(morning, world.Hickeys, world.SunLotion, 12.50m);
        TabletOrder tamperedUnit = Order(morning, world.Hickeys, world.SunLotion, 12.50m, unit: "kg");
        TabletOrder tamperedCode = Order(morning, world.Hickeys, world.SunLotion, 12.50m, productCode: "SKU-OTHER-EXPENSIVE");

        using HttpResponseMessage genuineResponse = await UploadAsync(genuine);
        using HttpResponseMessage unitResponse = await UploadAsync(tamperedUnit);
        using HttpResponseMessage codeResponse = await UploadAsync(tamperedCode);

        Assert.Equal(HttpStatusCode.Created, genuineResponse.StatusCode);
        Assert.Equal(OrderLifecycleStatus.Pending, (await OrderAsync(genuine.Id)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (unitResponse.StatusCode, await FaultAsync(unitResponse)));
        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (codeResponse.StatusCode, await FaultAsync(codeResponse)));
        Assert.Equal(1, await ReceivedCountAsync());
    }

    // An order taken with `snapshot`; its one line came from `lineSnapshot` when a Sync happened while the order was open.
    private static TabletOrder Order(TabletSnapshot snapshot, Guid locationId, Guid productId, decimal price, decimal quantity = 6m,
        TabletSnapshot? lineSnapshot = null, string? productCode = null, string? unit = null)
    {
        OrderSnapshotRef source = new(snapshot.Manifest.Version, snapshot.Manifest.BuiltUtc);
        TabletSnapshot lineSource = lineSnapshot ?? snapshot;
        SnapshotProduct? served = lineSource.Products.FirstOrDefault(product => product.Id == productId);
        OrderLine line = new(Guid.NewGuid(), productId, productCode ?? served?.Code ?? "SUN-030",
            served?.Name ?? "SPF30 Sun Lotion 200ml", quantity, unit ?? served?.Unit ?? "Each",
            new OrderLinePrice(price, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, price, true)]),
            new(lineSource.Manifest.Version, lineSource.Manifest.BuiltUtc));
        return new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.ReadyToSend, locationId, locationId,
            "colm", new DateOnly(2026, 10, 1), null, source, [line]);
    }

    private static TabletCall Call(TabletSnapshot snapshot, Guid locationId) =>
        new(CallContract.Schema, CallContract.CurrentVersion, Guid.NewGuid(), locationId, "colm", new DateOnly(2026, 10, 1),
            new DateTimeOffset(2026, 10, 1, 9, 15, 0, TimeSpan.FromHours(1)), CallChannel.InPerson,
            new(snapshot.Manifest.Version, snapshot.Manifest.BuiltUtc), "Presented the autumn range");

    private async Task<HttpResponseMessage> UploadAsync(TabletOrder order) => await PutAsync(TabletUploadContract.OrderPath(order.Id),
        JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder));

    private async Task<HttpResponseMessage> UploadAsync(TabletCall call) => await PutAsync(TabletUploadContract.CallPath(call.Id),
        JsonSerializer.Serialize(call, CallJsonContext.Default.TabletCall));

    private async Task<HttpResponseMessage> PutAsync(string path, string body)
    {
        using HttpClient client = _app.ClientAs("colm", [BusinessRoles.FieldSalesperson]);
        return await client.PutAsync(path, new StringContent(body, Encoding.UTF8, TabletUploadContract.MediaType));
    }

    private static async Task<string?> FaultAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty(UploadFaults.ProblemKey, out JsonElement fault) ? fault.GetString() : null;
    }

    private async Task HoldTierAsync(Guid locationId, PriceTier tier)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        Guid customer = await scope.ServiceProvider.GetRequiredService<DirectoryDbContext>().Locations
            .Where(location => location.Id == locationId).Select(location => location.CustomerId).SingleAsync();
        CatalogueDbContext db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
        db.PriceTiers.Add(tier);
        db.CustomerPriceTiers.Add(new CustomerPriceTier(customer, tier.Id));
        await db.SaveChangesAsync();
    }

    private async Task RewriteServedSnapshotAsLegacyAsync(string repSubject, DateTimeOffset builtUtc)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        byte[] existing = await db.ServedSnapshots.AsNoTracking()
            .Where(served => served.RepSubject == repSubject && served.BuiltUtc == builtUtc)
            .Select(served => served.Facts).SingleAsync();
        string json;
        using (GZipStream unzip = new(new MemoryStream(existing), CompressionMode.Decompress))
        using (StreamReader reader = new(unzip, Encoding.UTF8))
            json = await reader.ReadToEndAsync();
        using JsonDocument doc = JsonDocument.Parse(json);
        using MemoryStream legacyJson = new();
        using (Utf8JsonWriter writer = new(legacyJson))
        {
            writer.WriteStartObject();
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                if (!string.Equals(prop.Name, "servedProducts", StringComparison.OrdinalIgnoreCase))
                    prop.WriteTo(writer);
            writer.WriteEndObject();
        }
        using MemoryStream compressed = new();
        using (GZipStream gzip = new(compressed, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(legacyJson.ToArray());
        byte[] legacyBytes = compressed.ToArray();
        await db.ServedSnapshots.Where(served => served.RepSubject == repSubject && served.BuiltUtc == builtUtc)
            .ExecuteUpdateAsync(set => set.SetProperty(served => served.Facts, legacyBytes));
    }

    private async Task ForgetServedSnapshotsAsync()
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ServedSnapshots.ExecuteDeleteAsync();
    }

    private async Task<ReceivedOrder> OrderAsync(Guid id)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.AsNoTracking().SingleAsync(order => order.Id == id);
    }

    private async Task<OrderLifecycleEvent[]> LifecycleAsync(Guid id)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().OrderLifecycleEvents.AsNoTracking()
            .Where(step => step.OrderId == id).OrderBy(step => step.Sequence).ToArrayAsync();
    }

    private async Task<int> ReceivedCountAsync()
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ReceivedWork.CountAsync();
    }
}
