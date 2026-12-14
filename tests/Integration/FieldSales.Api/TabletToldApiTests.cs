using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Directory.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>WI-081 (T-8.5.1, scenarios 14–18): snapshot 1.9 carries the lines removed from the rep's accepted orders with whether the
/// shop has been told, and the server applies the rep's told records (D5, D6).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "TabletSync")]
public sealed class TabletToldApiTests(TabletSnapshotFixture fixture) : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private static readonly OrderSnapshotRef Morning = new("1.8", new DateTimeOffset(2026, 9, 28, 6, 30, 0, TimeSpan.Zero));
    private static readonly DateOnly TakenOn = new(2026, 9, 28);
    private static readonly DateTimeOffset TwentyPastTwo = new(2026, 9, 29, 14, 20, 0, TimeSpan.FromHours(1));
    private const string Spf30 = "SPF30 Sun Lotion 200ml", Aftersun = "Aftersun Gel 200ml", VitaminD = "Vitamin D 1000IU 90s";
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync() { await _app.ResetAsync(); _initialized = true; }
    public async Task DisposeAsync() { if (_initialized) await _app.ResetAsync(); }

    [Fact] // Scenario 14 (D6)
    public async Task Should_CarryEachRemovedLineWithItsReasonAndToldTime_When_TheSnapshotIsBuilt()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder order = await AcceptedAsync(murphys, Spf30, Aftersun, VitaminD), other = await AcceptedAsync(murphys, Aftersun);
        DateTimeOffset removedUtc = _app.Clock.GetUtcNow();
        await RemoveAsync(order, removedUtc, 2, 0);
        await RemoveAsync(other, removedUtc, 0);
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            (await db.OrderRemovedLines.SingleAsync(line => line.OrderId == other.Id)).Tell(TwentyPastTwo);
            await db.SaveChangesAsync();
        }

        TabletSnapshot snapshot = await _app.SyncAsync("colm");

        Assert.Equal("1.9", snapshot.Manifest.Version);
        // Each order's lines in the order they were captured, named as captured.
        Assert.Equal(new SnapshotRemovedLine[]
        {
            new(order.Id, order.Lines[0].Id, Spf30, OrderRemovedLine.NoLongerAvailable, removedUtc, null),
            new(order.Id, order.Lines[2].Id, VitaminD, OrderRemovedLine.NoLongerAvailable, removedUtc, null),
            new(other.Id, other.Lines[0].Id, Aftersun, OrderRemovedLine.NoLongerAvailable, removedUtc, TwentyPastTwo)
        }.OrderBy(line => line.OrderId), snapshot.RemovedLines!);
        Assert.Equal(3, snapshot.Manifest.Counts.RemovedLines);
        Assert.All(snapshot.SentOrders!, sent => Assert.Equal(TakenOn, sent.TakenOn));
    }

    [Fact] // Scenario 15 (D5)
    public async Task Should_SetToldOnTheNamedLines_When_AToldRecordIsReceived()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder order = await AcceptedAsync(murphys, Spf30, Aftersun, VitaminD);
        await RemoveAsync(order, _app.Clock.GetUtcNow(), 0, 1);
        DateTimeOffset earlier = TwentyPastTwo.AddHours(-3);
        await UploadAsync(Told(order, earlier, order.Lines[0].Id));
        // The third line wasn't removed and the first is already told: both are left as they are, not refused.
        TabletTold told = Told(order, TwentyPastTwo, [.. order.Lines.Select(line => line.Id)]);

        using HttpResponseMessage response = await PutAsync(told);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(new UploadReceipt(told.Id, UploadReceiptStatus.Received),
            await response.Content.ReadFromJsonAsync(UploadJsonContext.Default.UploadReceipt));
        Assert.Equal([(order.Lines[0].Id, earlier), (order.Lines[1].Id, TwentyPastTwo)], await ToldTimesAsync(order));
        Assert.Equal(ReceivedWorkKind.Told, (await WorkAsync(told.Id)).Kind);
    }

    [Fact] // Scenario 16 (D5)
    public async Task Should_ApplyItOnce_When_TheSameToldRecordIsSentAgain()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder order = await AcceptedAsync(murphys, Spf30, Aftersun);
        await RemoveAsync(order, _app.Clock.GetUtcNow(), 0);
        TabletTold told = Told(order, TwentyPastTwo, order.Lines[0].Id);
        await UploadAsync(told);
        await UploadAsync(Undo(told, TwentyPastTwo.AddMinutes(1)));

        // The first confirmation was lost, so the tablet sends the told record again after its undo was received.
        using HttpResponseMessage again = await PutAsync(told);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(new UploadReceipt(told.Id, UploadReceiptStatus.AlreadyReceived),
            await again.Content.ReadFromJsonAsync(UploadJsonContext.Default.UploadReceipt));
        Assert.Equal([(order.Lines[0].Id, (DateTimeOffset?)null)], await ToldTimesAsync(order));
    }

    [Fact] // Scenario 17 (D5)
    public async Task Should_ClearOnlyThatRecordsLines_When_AnUndoArrives()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder order = await AcceptedAsync(murphys, Spf30, Aftersun);
        await RemoveAsync(order, _app.Clock.GetUtcNow(), 0);
        TabletTold button = Told(order, TwentyPastTwo, order.Lines[0].Id);
        await UploadAsync(button);
        // A second removal reached the tablet, and a Call at the shop later recorded both lines as told.
        await RemoveAsync(order, _app.Clock.GetUtcNow(), 1);
        DateTimeOffset called = TwentyPastTwo.AddMinutes(45);
        TabletTold call = Told(order, called, order.Lines[0].Id, order.Lines[1].Id) with { CallId = Guid.NewGuid() };
        await UploadAsync(call);

        await UploadAsync(Undo(call, called.AddMinutes(1)));

        Assert.Equal([(order.Lines[0].Id, TwentyPastTwo), (order.Lines[1].Id, (DateTimeOffset?)null)], await ToldTimesAsync(order));
        await UploadAsync(Undo(button, called.AddMinutes(2)));
        Assert.Equal([(order.Lines[0].Id, (DateTimeOffset?)null), (order.Lines[1].Id, null)], await ToldTimesAsync(order));
    }

    [Fact] // Scenario 18 (D5)
    public async Task Should_RefuseTheToldRecord_When_ItNamesAnotherRepsOrder()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder aoifes = await AcceptedAsync(murphys, Spf30);
        await RemoveAsync(aoifes, _app.Clock.GetUtcNow(), 0);
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.Where(order => order.Id == aoifes.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(order => order.CapturingRep, "aoife"));
        TabletTold told = Told(aoifes, TwentyPastTwo, aoifes.Lines[0].Id);

        using HttpResponseMessage response = await PutAsync(told);

        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.NotYours), (response.StatusCode, await FaultAsync(response)));
        Assert.Equal([(aoifes.Lines[0].Id, (DateTimeOffset?)null)], await ToldTimesAsync(aoifes));
        Assert.Null(await WorkOrNullAsync(told.Id));
    }

    [Fact] // D5: the order must be one the server holds, at the Location the record names
    public async Task Should_RefuseTheToldRecord_When_ItsOrderIsUnknownOrAtAnotherLocation()
    {
        Guid murphys = await MurphysAsync();
        TabletOrder order = await AcceptedAsync(murphys, Spf30);
        await RemoveAsync(order, _app.Clock.GetUtcNow(), 0);

        using HttpResponseMessage unknown = await PutAsync(Told(order, TwentyPastTwo, order.Lines[0].Id) with { OrderId = Guid.NewGuid() });
        using HttpResponseMessage elsewhere = await PutAsync(Told(order, TwentyPastTwo, order.Lines[0].Id) with { LocationId = Guid.NewGuid() });

        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.Incomplete), (unknown.StatusCode, await FaultAsync(unknown)));
        Assert.Equal((HttpStatusCode.BadRequest, UploadFaults.Incomplete), (elsewhere.StatusCode, await FaultAsync(elsewhere)));
        Assert.Equal([(order.Lines[0].Id, (DateTimeOffset?)null)], await ToldTimesAsync(order));
    }

    private async Task<Guid> MurphysAsync()
    {
        Geography places = await _app.SeedGeographyAsync();
        Guid murphys = await _app.CustomerAsync("Murphy's Pharmacy", places.Arklow.Id);
        await _app.AssignAsync("colm", TerritoryLevel.Town, places.Arklow.Id);
        return murphys;
    }

    // Received through the receiver the upload endpoint uses, then accepted as head office's cut-off would.
    private async Task<TabletOrder> AcceptedAsync(Guid location, params string[] products)
    {
        Guid id = Guid.NewGuid();
        OrderLine[] lines = [.. products.Select(name => new OrderLine(Guid.NewGuid(), Guid.NewGuid(), "CODE", name, 6m, "Each",
            new OrderLinePrice(2.50m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, 2.50m, true)]), Morning))];
        TabletOrder order = new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, location, location,
            "colm", TakenOn, null, Morning, lines);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        ReceiveResult result = await scope.ServiceProvider.GetRequiredService<TabletWorkReceiver>().ReceiveOrderAsync(id, "colm",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder)), CancellationToken.None);
        Assert.Equal(ReceiveOutcome.Received, result.Outcome);
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Assert.Equal(1, await db.Orders.Where(item => item.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(item => item.Status, OrderLifecycleStatus.Accepted).SetProperty(item => item.AcceptedUtc, item => item.ReceivedUtc)));
        return order;
    }

    // Stands in for acceptance at the cut-off; which lines it removes is covered by the WI-080 acceptance tests.
    private async Task RemoveAsync(TabletOrder order, DateTimeOffset removedUtc, params int[] positions)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.OrderRemovedLines.AddRange(positions.Select(position =>
            OrderRemovedLine.Of(order.Id, order.Lines[position], NotOrderableReason.Retired, removedUtc)));
        await db.SaveChangesAsync();
    }

    private static TabletTold Told(TabletOrder order, DateTimeOffset at, params Guid[] lines) =>
        new(ToldContract.Schema, ToldContract.CurrentVersion, Guid.NewGuid(), ToldKind.Told, "colm", order.Id, order.LocationId, lines, at);

    private static TabletTold Undo(TabletTold told, DateTimeOffset at) =>
        told with { Id = Guid.NewGuid(), Kind = ToldKind.Undo, RecordedUtc = at, CallId = null, Undoes = told.Id };

    private async Task<HttpResponseMessage> PutAsync(TabletTold told)
    {
        using HttpClient client = _app.ClientAs("colm", [BusinessRoles.FieldSalesperson]);
        return await client.PutAsync(TabletUploadContract.ToldRecordPath(told.Id), new StringContent(
            JsonSerializer.Serialize(told, ToldJsonContext.Default.TabletTold), Encoding.UTF8, TabletUploadContract.MediaType));
    }

    private async Task UploadAsync(TabletTold told)
    {
        using HttpResponseMessage response = await PutAsync(told);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string?> FaultAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty(UploadFaults.ProblemKey, out JsonElement fault) ? fault.GetString() : null;
    }

    // The order's removed lines in captured order, with when the shop was told.
    private async Task<(Guid LineId, DateTimeOffset? ToldUtc)[]> ToldTimesAsync(TabletOrder order)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().OrderRemovedLines.AsNoTracking()
            .Where(line => line.OrderId == order.Id).Select(line => new { line.LineId, line.ToldUtc }).ToArrayAsync();
        return [.. rows.OrderBy(row => order.Lines.ToList().FindIndex(line => line.Id == row.LineId)).Select(row => (row.LineId, row.ToldUtc))];
    }

    private async Task<ReceivedWork> WorkAsync(Guid id) => (await WorkOrNullAsync(id))!;

    private async Task<ReceivedWork?> WorkOrNullAsync(Guid id)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ReceivedWork.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id);
    }
}
