using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>WI-080 (T-8.4.1) agreed scenarios 11 and 12: an Accepted order with lines removed at acceptance, as H-02 and H-03 read
/// it. "Total accepted" leaves the removed lines out, and despatch ignores them so the rest can reach All sent (D10). How lines are
/// removed is covered by OrderLineRemovalTests.</summary>
public sealed partial class OrderViewApiTests
{
    private static readonly (decimal Quantity, string Unit, decimal Price)[] SunCare = [(12m, "Each", 2.50m), (2.5m, "kg", 4.10m)];

    [Fact] // 11
    public async Task Should_ShowBothTotals_When_NoneOneOrEveryLineIsRemoved()
    {
        Guid none = await AcceptedAsync(SunCare);
        (Guid one, _) = await AcceptedRemovingAsync([1], SunCare);
        (Guid every, _) = await AcceptedRemovingAsync([0, 1], SunCare);

        OrderRecord[] records = [await RecordAsync(none), await RecordAsync(one), await RecordAsync(every)];

        Assert.Equal([40.25m, 40.25m, 40.25m], records.Select(record => record.TotalAsCaptured));
        Assert.Equal([40.25m, 30.00m, 0m], records.Select(record => record.TotalAccepted!.Value));
        Assert.All(records, record => Assert.Equal(2, record.Lines.Count));
        // Nothing has gone yet. With every line removed there is nothing to send, so no despatch is offered (D2) and the order
        // isn't "all sent".
        Assert.All(records, record => Assert.Equal(OrderViewContract.NotSent, record.Fulfilment));
        Assert.Equal([true, true, false], records.Select(record => record.Actions!.Contains(OrderViewContract.Despatch)));
        Assert.Empty((await DespatchFormAsync(every)).Lines);
    }

    [Fact] // 12
    public async Task Should_NotOfferTheRemovedLineAndReachAllSent_When_TheRestIsDespatched()
    {
        (Guid id, IReadOnlyList<OrderLine> lines) = await AcceptedRemovingAsync([1], (36m, "Each", 2.50m), (2.5m, "kg", 4.10m));
        _app.Clock.UtcNow = Utc("2026-10-12T09:00:00Z");
        using HttpClient office = HeadOffice();
        DateOnly today = new(2026, 10, 12);

        DespatchForm form = await DespatchFormAsync(id);
        Assert.Equal([lines[0].Id], form.Lines.Select(line => line.LineId));
        using HttpResponseMessage removed = await office.PostAsJsonAsync(OrderViewContract.DespatchesPath(id),
            new DespatchRequest(today, [new(lines[1].Id, 1)]));
        Assert.Equal(HttpStatusCode.BadRequest, removed.StatusCode);
        Assert.Equal(["A line isn't on this order."], (await removed.Content.ReadFromJsonAsync<ProblemErrors>())!.Errors[OrderFulfilment.LinesField]);

        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.DespatchesPath(id),
            new DespatchRequest(today, [new(lines[0].Id, 36)])));

        OrderRecord record = await RecordAsync(id);
        Assert.Equal(OrderViewContract.AllSent, record.Fulfilment);
        Assert.DoesNotContain(OrderViewContract.Despatch, record.Actions!);
        Assert.Equal([(decimal?)0m, null], record.Lines.Select(line => line.Outstanding));
        Assert.Null(record.Lines[1].Sent);
        Assert.Equal(OrderViewContract.AllSent, (await DespatchFormAsync(id)).Fulfilment);
    }

    /// <summary>An order accepted at Thursday's cut-off with the lines at <paramref name="removed"/> removed, as acceptance records
    /// a line whose product was retired.</summary>
    private async Task<(Guid Id, IReadOnlyList<OrderLine> Lines)> AcceptedRemovingAsync(int[] removed,
        params (decimal Quantity, string Unit, decimal Price)[] lines)
    {
        Guid id = await AcceptedAsync(lines);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string body = await db.ReceivedWork.Where(work => work.Id == id).Select(work => work.Body).SingleAsync();
        IReadOnlyList<OrderLine> captured = JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)!.Lines;
        db.OrderRemovedLines.AddRange(removed.Select(index =>
            OrderRemovedLine.Of(id, captured[index], NotOrderableReason.Retired, ThursdayCutOff)));
        await db.SaveChangesAsync();
        return (id, captured);
    }
}
