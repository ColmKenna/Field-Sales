using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>WI-069 (T-7.1.2) agreed scenarios L1, L3, L4, A1 and A2, and D9: head office's order list and order record from the
/// API. The API's clock reads 30 September 23:30 UTC, which is Thursday 1 October in Dublin (UTC+1), with a 4pm cut-off.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed partial class OrderViewApiTests(TabletSnapshotFixture fixture) : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private static readonly OrderSnapshotRef Morning = new("1.3", new DateTimeOffset(2026, 9, 30, 6, 30, 0, TimeSpan.Zero));
    private static readonly DateTimeOffset ThursdayCutOff = Utc("2026-10-01T15:00:00Z");
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private Guid _murphys, _careys;

    public async Task InitializeAsync()
    {
        await _app.ResetAsync();
        _app.Staff.Name("colm", "Colm Kenna");
        Geography places = await _app.SeedGeographyAsync();
        _murphys = await _app.CustomerAsync("Murphy's Pharmacy", places.Arklow.Id);
        _careys = await _app.CustomerAsync("Carey's Pharmacy", places.Rathdrum.Id);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact] // L1
    public async Task Should_OpenOnTodaysPendingOrders_When_HeadOfficeOpensTheOrderList()
    {
        Day day = await SeedDayAsync();

        OrderListPage list = await ListAsync("");

        Assert.Equal((new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1), OrderViewContract.Pending, 1, 2),
            (list.Date, list.Today, list.Status, list.Page, list.Matching));
        Assert.Equal([day.Pending, day.NoCutOff], list.Orders.Select(order => order.Id));
        OrderListItem first = list.Orders[0];
        Assert.Equal((OrderViewContract.Reference(day.Pending), "Murphy's Pharmacy, Arklow", "Colm Kenna", OrderViewContract.Pending,
                (DateTimeOffset?)ThursdayCutOff, 40.25m),
            (first.Reference, first.Location, first.Rep, first.Status, first.DueUtc, first.Value));
        Assert.Null(list.Orders[1].DueUtc);
        // The footer counts the day under every filter but status: Pending, Accepted and the order with no cut-off yet.
        Assert.Equal((3, 2, (TimeOnly?)new TimeOnly(16, 0)), (list.DayOrders, list.DayPending, list.CutOff));
        Assert.Equal(["Carey's Pharmacy, Rathdrum", "Murphy's Pharmacy, Arklow"], list.Locations.Select(choice => choice.Name));
        // A rep the directory doesn't know reads as their subject.
        Assert.Equal([("aoife", "aoife"), ("colm", "Colm Kenna")], list.Reps.Select(choice => (choice.Value, choice.Name)));
    }

    [Fact] // L3
    public async Task Should_NarrowTheList_When_FilteringByStatusDateLocationOrRep()
    {
        Day day = await SeedDayAsync();

        Assert.Equal([day.Accepted], await IdsAsync("?status=Accepted"));
        Assert.Equal([day.Pending, day.Accepted, day.NoCutOff], await IdsAsync("?status=all"));
        Assert.Equal([day.Tomorrow], await IdsAsync("?date=2026-10-02"));
        Assert.Equal([day.Yesterday], await IdsAsync("?date=2026-09-30"));
        Assert.Equal([day.Accepted, day.NoCutOff], await IdsAsync($"?status=All&location={_careys}"));
        Assert.Equal([day.Accepted], await IdsAsync("?status=All&rep=aoife"));

        OrderListPage careys = await ListAsync($"?location={_careys}");
        Assert.Equal((2, 1), (careys.DayOrders, careys.DayPending));
        Assert.Equal(2, careys.Locations.Count); // The choices stay the whole day's.
    }

    [Fact] // L4
    public async Task Should_FindAnOrder_When_SearchingByOrderNumberOrLocation()
    {
        Day day = await SeedDayAsync();
        string reference = OrderViewContract.Reference(day.Pending);

        Assert.Equal([day.Pending], await IdsAsync($"?q={reference[..6]}"));
        Assert.Equal([day.Pending], await IdsAsync($"?q={reference[2..].ToLowerInvariant()}"));
        Assert.Equal([day.Pending], await IdsAsync("?q=%20murphy%20"));
        Assert.Equal([day.Accepted, day.NoCutOff], await IdsAsync("?status=All&q=Rathdrum"));
        Assert.Empty(await IdsAsync("?q=Kilkenny"));
        Assert.Empty(await IdsAsync("?q=%25"));
    }

    [Fact] // A1
    public async Task Should_RefuseOrderViews_When_TheCallerIsNotHeadOffice()
    {
        Day day = await SeedDayAsync();
        foreach (string role in new[] { BusinessRoles.FieldSalesperson, BusinessRoles.SalesManager })
        {
            using HttpClient other = _app.ClientAs("someone", [role]);
            using HttpResponseMessage list = await other.GetAsync(OrderViewContract.OrdersPath);
            using HttpResponseMessage record = await other.GetAsync(OrderViewContract.OrderPath(day.Pending));
            Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (list.StatusCode, record.StatusCode));
        }

        using HttpClient office = HeadOffice();
        using HttpResponseMessage missing = await office.GetAsync(OrderViewContract.OrderPath(Guid.NewGuid()));
        using HttpResponseMessage badStatus = await office.GetAsync(OrderViewContract.OrdersPath + "?status=Shipped");
        using HttpResponseMessage longSearch = await office.GetAsync(OrderViewContract.OrdersPath + "?q=" + new string('x', 101));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
            (missing.StatusCode, badStatus.StatusCode, longSearch.StatusCode));
    }

    [Fact] // A2
    public async Task Should_ValueEachOrderFromItsLinesAsCaptured_When_Listing()
    {
        Day day = await SeedDayAsync();

        OrderRecord pending = await RecordAsync(day.Pending);
        OrderRecord accepted = await RecordAsync(day.Accepted);

        Assert.Equal(
            [("CODE-0", "Product 0", 12m, "Each", 2.50m, OrderContract.BasePriceLabel, 30.00m), ("CODE-1", "Product 1", 2.5m, "kg", 4.10m, OrderContract.BasePriceLabel, 10.25m)],
            pending.Lines.Select(line => (line.ProductCode, line.ProductName, line.Quantity, line.Unit, line.Price, line.PriceLabel, line.Amount)));
        Assert.Equal((OrderViewContract.Reference(day.Pending), "Murphy's Pharmacy, Arklow", "Colm Kenna", new DateOnly(2026, 10, 1),
                Utc("2026-10-01T09:00:00Z"), OrderViewContract.Pending, (DateTimeOffset?)ThursdayCutOff, (DateTimeOffset?)null, 40.25m, (decimal?)null),
            (pending.Reference, pending.Location, pending.CapturedBy, pending.TakenOn, pending.ReceivedUtc, pending.Status, pending.DueUtc,
                pending.AcceptedUtc, pending.TotalAsCaptured, pending.TotalAccepted));
        Assert.Empty(pending.Notes);
        Assert.Equal((OrderViewContract.Accepted, (DateTimeOffset?)ThursdayCutOff, 5.00m, (decimal?)5.00m, "aoife"),
            (accepted.Status, accepted.AcceptedUtc, accepted.TotalAsCaptured, accepted.TotalAccepted, accepted.CapturedBy));
        Assert.Equal(40.25m, (await ListAsync("")).Orders.Single(order => order.Id == day.Pending).Value);
    }

    [Fact] // D9
    public async Task Should_AnswerServiceUnavailable_When_RepNamesCannotBeRead()
    {
        Day day = await SeedDayAsync();
        _app.Staff.Unavailable = true;

        using HttpClient office = HeadOffice();
        using HttpResponseMessage list = await office.GetAsync(OrderViewContract.OrdersPath);
        using HttpResponseMessage record = await office.GetAsync(OrderViewContract.OrderPath(day.Pending));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable), (list.StatusCode, record.StatusCode));
    }

    private sealed record Day(Guid Pending, Guid Accepted, Guid NoCutOff, Guid Tomorrow, Guid Yesterday);

    /// <summary>Thursday 1 October's orders, and one each side of it.</summary>
    private async Task<Day> SeedDayAsync()
    {
        Guid pending = await OrderAsync(_murphys, "colm", Utc("2026-10-01T09:00:00Z"), ThursdayCutOff, (12m, "Each", 2.50m), (2.5m, "kg", 4.10m));
        Guid accepted = await OrderAsync(_careys, "aoife", Utc("2026-10-01T08:00:00Z"), ThursdayCutOff, (2m, "Each", 2.50m));
        // Received at 00:15 on 1 October in Dublin while acceptance had no cut-off for it: today by the day it was received.
        Guid noCutOff = await OrderAsync(_careys, "colm", Utc("2026-09-30T23:15:00Z"), null, (1m, "Each", 2.50m));
        Guid tomorrow = await OrderAsync(_murphys, "colm", Utc("2026-10-01T16:00:00Z"), Utc("2026-10-02T12:00:00Z"), (1m, "Each", 2.50m));
        Guid yesterday = await OrderAsync(_murphys, "colm", Utc("2026-09-30T09:00:00Z"), Utc("2026-09-30T15:00:00Z"), (1m, "Each", 2.50m));
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        ReceivedOrder order = await db.Orders.FindAsync(accepted) ?? throw new InvalidOperationException();
        order.Accept(ThursdayCutOff);
        await db.SaveChangesAsync();
        return new(pending, accepted, noCutOff, tomorrow, yesterday);
    }

    private async Task<Guid> OrderAsync(Guid location, string rep, DateTimeOffset receivedUtc, DateTimeOffset? dueUtc,
        params (decimal Quantity, string Unit, decimal Price)[] lines)
    {
        Guid id = Guid.NewGuid();
        OrderLine[] captured = [.. lines.Select((line, index) => new OrderLine(Guid.NewGuid(), Guid.NewGuid(), $"CODE-{index}", $"Product {index}",
            line.Quantity, line.Unit, new OrderLinePrice(line.Price, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, line.Price, true)]), Morning))];
        TabletOrder order = new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, location, location, rep,
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(receivedUtc, FieldSales.Pricing.BusinessCalendar.TimeZone).DateTime), null,
            Morning, captured);
        string body = JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.ReceivedWork.Add(ReceivedWork.Create(id, ReceivedWorkKind.Order, rep, receivedUtc,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))), body));
        db.Orders.Add(ReceivedOrder.Pending(order, receivedUtc, dueUtc));
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<OrderListPage> ListAsync(string query)
    {
        using HttpClient office = HeadOffice();
        using HttpResponseMessage response = await office.GetAsync(OrderViewContract.OrdersPath + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderListPage>())!;
    }

    private async Task<Guid[]> IdsAsync(string query) => [.. (await ListAsync(query)).Orders.Select(order => order.Id)];

    private async Task<OrderRecord> RecordAsync(Guid id)
    {
        using HttpClient office = HeadOffice();
        using HttpResponseMessage response = await office.GetAsync(OrderViewContract.OrderPath(id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderRecord>())!;
    }

    private HttpClient HeadOffice() => _app.ClientAs("orla", [BusinessRoles.HeadOfficeUser]);

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
