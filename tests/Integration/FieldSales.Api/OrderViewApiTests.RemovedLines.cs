using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FieldSales.Api.Tests;

/// <summary>WI-080 (T-8.4.1) agreed scenarios 11 to 13: an Accepted order with lines removed at acceptance, as H-02 and H-03 read
/// it. "Total accepted" leaves the removed lines out, despatch ignores them so the rest can reach All sent (D10), and H-02 says
/// which were removed and why, with a note naming the rep (D6, D7). How lines are removed is covered by OrderLineRemovalTests.
/// </summary>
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

    [Fact] // 13
    public async Task Should_ReadTheUnavailableLineNoteWithTheRepsName_When_ALineWasRemoved()
    {
        (Guid one, _) = await AcceptedRemovingAsync([1], SunCare);
        (Guid two, _) = await AcceptedRemovingAsync([0, 2], [.. SunCare, (6m, "Each", 1.20m)]);
        await AnnotateAsync(two, new OrderNote("Oversold", OrderAnnotationRank.Oversold, "Oversold — 4 of SPF30 routed to allocation"),
            new OrderNote("Large", OrderAnnotationRank.Large, "Large — 3.2× target for October"));

        OrderRecord first = await RecordAsync(one);
        OrderRecord second = await RecordAsync(two);

        Assert.Equal(["1 line could not be supplied and was removed — Colm Kenna prompted to tell the customer"], first.Notes);
        // Placed at its rank among the notes recorded at acceptance: after Oversold, before Large.
        Assert.Equal(
            [
                "Oversold — 4 of SPF30 routed to allocation",
                "2 lines could not be supplied and were removed — Colm Kenna prompted to tell the customer",
                "Large — 3.2× target for October"
            ], second.Notes);
        Assert.Equal([null, OrderRemovedLine.NoLongerAvailable], first.Lines.Select(line => line.RemovedReason));
        Assert.Equal([OrderRemovedLine.NoLongerAvailable, null, OrderRemovedLine.NoLongerAvailable],
            second.Lines.Select(line => line.RemovedReason));
        // A removed line keeps its captured amount, which counts only in the captured total, and has no despatch figures.
        Assert.Equal((10.25m, (decimal?)null, true), (first.Lines[1].Amount, first.Lines[1].Outstanding, first.Lines[1].Sent is null));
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

    /// <summary>Records <paramref name="notes"/> on the order as acceptance would, most consequential first.</summary>
    private async Task AnnotateAsync(Guid id, params OrderNote[] notes)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync(item => item.Id == id);
        string body = await db.ReceivedWork.Where(work => work.Id == id).Select(work => work.Body).SingleAsync();
        OrderAnnotations annotations = new([.. notes.Select(note => new FixedNote(note))], NullLogger<OrderAnnotations>.Instance);
        db.OrderAnnotations.AddRange(await annotations.AnnotateAsync(
            new OrderAnnotationContext(order, JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)!), ThursdayCutOff, default));
        await db.SaveChangesAsync();
    }
}
