using System.Net;
using System.Net.Http.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>WI-072 (T-7.3.1) despatch recording through the API: the H-03 form, recording a despatch, and the record's lines
/// with what was sent and what is outstanding. The rules and the race are covered by OrderDespatchRulesTests and
/// OrderDespatchTests.</summary>
public sealed partial class OrderViewApiTests
{
    [Fact]
    public async Task Should_Return204AndShowTheLinesSentAndOutstanding_When_HeadOfficeRecordsADespatch()
    {
        Day day = await SeedDayAsync();
        Guid accepted = await AcceptedAsync((36m, "Each", 2.50m), (2.5m, "kg", 4.10m));
        _app.Clock.UtcNow = Utc("2026-10-12T09:00:00Z");
        using HttpClient office = HeadOffice();

        DespatchForm form = await DespatchFormAsync(accepted);
        Assert.Equal((OrderViewContract.Accepted, OrderViewContract.NotSent, new DateOnly(2026, 10, 12), (DateOnly?)new DateOnly(2026, 10, 1)),
            (form.Status, form.Fulfilment, form.Today, form.AcceptedOn));
        Assert.Equal([36m, 2.5m], form.Lines.Select(line => line.Outstanding));
        Assert.Contains(OrderViewContract.Despatch, (await RecordAsync(accepted)).Actions!);

        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.DespatchesPath(accepted),
            new DespatchRequest(new DateOnly(2026, 10, 12), [new(form.Lines[0].LineId, 24), new(form.Lines[1].LineId, 2.5m)])));

        OrderRecord record = await RecordAsync(accepted);
        Assert.Equal(OrderViewContract.PartlySent, record.Fulfilment);
        Assert.Equal([new OrderLineSent(new DateOnly(2026, 10, 12), 24)], record.Lines[0].Sent!);
        Assert.Equal([12m, 0m], record.Lines.Select(line => line.Outstanding!.Value));
        Assert.Contains(OrderViewContract.Despatch, record.Actions!);

        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.DespatchesPath(accepted),
            new DespatchRequest(new DateOnly(2026, 10, 12), [new(form.Lines[0].LineId, 12)])));
        OrderRecord all = await RecordAsync(accepted);
        Assert.Equal(OrderViewContract.AllSent, all.Fulfilment);
        Assert.DoesNotContain(OrderViewContract.Despatch, all.Actions!);
        // A Pending order's record carries no despatch figures.
        OrderRecord pending = await RecordAsync(day.Pending);
        Assert.Equal(((string?)null, (decimal?)null), (pending.Fulfilment, pending.Lines[0].Outstanding));
    }

    [Fact] // S4
    public async Task Should_Return400WithOnlyNOutstanding_When_AQuantityIsTooHigh()
    {
        Guid accepted = await AcceptedAsync((36m, "Each", 2.50m));
        _app.Clock.UtcNow = Utc("2026-10-12T09:00:00Z");
        using HttpClient office = HeadOffice();
        Guid line = (await DespatchFormAsync(accepted)).Lines[0].LineId;

        using HttpResponseMessage tooMany = await office.PostAsJsonAsync(OrderViewContract.DespatchesPath(accepted),
            new DespatchRequest(new DateOnly(2026, 10, 12), [new(line, 40)]));
        using HttpResponseMessage noDate = await office.PostAsJsonAsync(OrderViewContract.DespatchesPath(accepted),
            new DespatchRequest(null, [new(line, 1)]));
        using HttpResponseMessage future = await office.PostAsJsonAsync(OrderViewContract.DespatchesPath(accepted),
            new DespatchRequest(new DateOnly(2026, 10, 13), [new(line, 1)]));

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
            (tooMany.StatusCode, noDate.StatusCode, future.StatusCode));
        Assert.Equal(["Only 36 outstanding"], (await tooMany.Content.ReadFromJsonAsync<ProblemErrors>())!.Errors[line.ToString()]);
        Assert.Equal(["Enter the despatch date."], (await noDate.Content.ReadFromJsonAsync<ProblemErrors>())!.Errors["despatchedOn"]);
        Assert.Equal(["The despatch date can't be in the future."], (await future.Content.ReadFromJsonAsync<ProblemErrors>())!.Errors["despatchedOn"]);
        Assert.Equal(OrderViewContract.NotSent, (await RecordAsync(accepted)).Fulfilment);
    }

    [Fact]
    public async Task Should_Return409_When_TheOrderIsNotAccepted()
    {
        Day day = await SeedDayAsync();
        using HttpClient office = HeadOffice();
        DespatchForm pending = await DespatchFormAsync(day.Pending);

        Assert.Equal((OrderViewContract.Pending, (string?)null), (pending.Status, pending.Fulfilment));
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(office, OrderViewContract.DespatchesPath(day.Pending),
            new DespatchRequest(pending.Today, [new(pending.Lines[0].LineId, 1)])));
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(office, OrderViewContract.DespatchesPath(Guid.NewGuid()),
            new DespatchRequest(pending.Today, [new(Guid.NewGuid(), 1)])));
        using HttpResponseMessage unknown = await office.GetAsync(OrderViewContract.DespatchFormPath(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Should_Return403_When_TheCallerIsNotHeadOffice()
    {
        Day day = await SeedDayAsync();
        foreach (string role in new[] { BusinessRoles.FieldSalesperson, BusinessRoles.SalesManager })
        {
            using HttpClient other = _app.ClientAs("someone", [role]);
            using HttpResponseMessage form = await other.GetAsync(OrderViewContract.DespatchFormPath(day.Accepted));
            Assert.Equal(HttpStatusCode.Forbidden, form.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(other, OrderViewContract.DespatchesPath(day.Accepted),
                new DespatchRequest(new DateOnly(2026, 10, 1), [new(Guid.NewGuid(), 1)])));
        }
    }

    /// <summary>An order for Murphy's received on Thursday 1 October and accepted at that day's cut-off.</summary>
    private async Task<Guid> AcceptedAsync(params (decimal Quantity, string Unit, decimal Price)[] lines)
    {
        Guid id = await OrderAsync(_murphys, "colm", Utc("2026-10-01T09:00:00Z"), ThursdayCutOff, lines);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        (await db.Orders.FindAsync(id) ?? throw new InvalidOperationException()).Accept(ThursdayCutOff);
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<DespatchForm> DespatchFormAsync(Guid id)
    {
        using HttpClient office = HeadOffice();
        using HttpResponseMessage response = await office.GetAsync(OrderViewContract.DespatchFormPath(id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DespatchForm>())!;
    }
}
