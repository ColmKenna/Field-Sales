using System.Net;
using System.Net.Http.Json;
using FieldSales.Api.Ordering;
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

    private async Task<string[]> OrderBodiesAsync()
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ReceivedWork.AsNoTracking()
            .OrderBy(item => item.Id).Select(item => item.Body).ToArrayAsync();
    }
}
