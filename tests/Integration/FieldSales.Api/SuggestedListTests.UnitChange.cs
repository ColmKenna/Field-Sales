using System.Net;
using System.Net.Http.Json;
using FieldSales.Api.Ordering;
using FieldSales.Catalogue.Contracts;
using FieldSales.Snapshot.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>WI-068 (T-1.4.2, PRD-US-003 S5) characterisation, before any change: what happens today when a product that already
/// has orders changes unit. C2: the unit endpoint allows it (it never passes the domain's has-orders guard). C3: every order keeps
/// the unit its lines were captured in — the stored body and the snapshot's recent quantities never read the product's unit.</summary>
public sealed partial class SuggestedListTests
{
    // C2 and C3.
    [Fact]
    public async Task Should_ChangeTheUnitAndKeepEveryOrderInItsOwnUnit_When_AProductWithEachOrdersChangesToKg()
    {
        (Guid murphys, Guid[] product) = await MurphysAsync(products: 1);
        await ReceiveOrderWithAsync(murphys, new DateOnly(2026, 9, 8), accepted: true, (product[0], 12m, "Each"));
        await ReceiveOrderWithAsync(murphys, new DateOnly(2026, 9, 15), accepted: true, (product[0], 6m, "Each"));
        string[] bodiesBefore = await OrderBodiesAsync();

        using HttpClient headOffice = _app.ClientAs("orla", [BusinessRoles.HeadOfficeUser]);
        using HttpResponseMessage changed = await headOffice.PutAsJsonAsync($"/catalogue/products/{product[0]}/unit",
            new { Unit = "kg", QuantityStep = 0.5m, MinimumQuantity = 1.0m });
        TabletSnapshot snapshot = await _app.SyncAsync("colm");

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode); // Today nothing stops it: the API passes hasOrders: false.
        Assert.Equal(bodiesBefore, await OrderBodiesAsync()); // Captured orders are stored exactly as received.
        SnapshotProduct sent = Assert.Single(snapshot.Products, item => item.Id == product[0]);
        Assert.Equal(("kg", (decimal?)0.5m, (decimal?)1.0m), (sent.Unit, sent.QuantityStep, sent.MinimumQuantity));
        Assert.Equal([new(6m, "Each"), new(12m, "Each")],
            Assert.Single(snapshot.RecentOrderLines!, line => line.ProductId == product[0]).Quantities!);
    }

    // U1: each order counts once per unit it has the product in, whatever its status; other products' orders don't count.
    [Fact]
    public async Task Should_CountEachOrderOncePerUnit_When_TheProductHasOrders()
    {
        (Guid murphys, Guid[] product) = await MurphysAsync(products: 2);
        for (int order = 0; order < 10; order++)
            await ReceiveOrderWithAsync(murphys, new DateOnly(2026, 9, 1).AddDays(order), accepted: true, (product[0], 12m, "Each"));
        await ReceiveOrderWithAsync(murphys, new DateOnly(2026, 9, 14), accepted: true,
            (product[0], 6m, "Each"), (product[0], 6m, "Each"), (product[1], 1m, "Each")); // On the order twice: one order.
        await ReceiveOrderWithAsync(murphys, new DateOnly(2026, 9, 15), accepted: false, (product[0], 4m, "Each")); // Pending.
        await ReceiveOrderWithAsync(murphys, new DateOnly(2026, 9, 16), accepted: true, (product[0], 2.5m, "kg"), (product[0], 3m, "Each"));
        await ReceiveOrderWithAsync(murphys, new DateOnly(2026, 9, 17), accepted: true, (product[1], 9m, "Each")); // Another product.
        using HttpClient headOffice = _app.ClientAs("orla", [BusinessRoles.HeadOfficeUser]);

        ProductOrderUnit[] units = (await headOffice.GetFromJsonAsync<ProductOrderUnit[]>($"/catalogue/products/{product[0]}/order-units"))!;
        ProductOrderUnit[] other = (await headOffice.GetFromJsonAsync<ProductOrderUnit[]>($"/catalogue/products/{product[1]}/order-units"))!;

        Assert.Equal([new("Each", 13), new("kg", 1)], units);
        Assert.Equal([new("Each", 2)], other);
    }

    [Fact]
    public async Task Should_RefuseTheOrderCount_When_TheProductIsUnknownOrTheCallerIsNotHeadOffice()
    {
        (_, Guid[] product) = await MurphysAsync(products: 1);
        using HttpClient headOffice = _app.ClientAs("orla", [BusinessRoles.HeadOfficeUser]);
        using HttpClient rep = _app.ClientAs("colm", [BusinessRoles.FieldSalesperson]);

        using HttpResponseMessage unknown = await headOffice.GetAsync($"/catalogue/products/{Guid.NewGuid()}/order-units");
        using HttpResponseMessage refused = await rep.GetAsync($"/catalogue/products/{product[0]}/order-units");
        ProductOrderUnit[] none = (await headOffice.GetFromJsonAsync<ProductOrderUnit[]>($"/catalogue/products/{product[0]}/order-units"))!;

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.Forbidden), (unknown.StatusCode, refused.StatusCode));
        Assert.Empty(none);
    }

    private async Task<string[]> OrderBodiesAsync()
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ReceivedWork.AsNoTracking()
            .OrderBy(item => item.Id).Select(item => item.Body).ToArrayAsync();
    }
}
