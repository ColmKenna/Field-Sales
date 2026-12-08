using System.Net;
using System.Net.Http.Json;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;

namespace FieldSales.Api.Tests;

/// <summary>WI-071 (T-7.2.2): the H-06 held orders list through the API. Every Held order whatever its day, oldest hold first,
/// with its note and when it was held; only Head Office Users read it.</summary>
public sealed partial class OrderViewApiTests
{
    [Fact]
    public async Task Should_ListEveryHeldOrderOldestHoldFirst_When_OrdersAreHeldOnDifferentDays()
    {
        Day day = await SeedDayAsync();
        using HttpClient office = HeadOffice();
        // Held in a different order from the one they were received in, and across three business days.
        await HoldAtAsync(office, day.Tomorrow, "Suspected duplicate", "2026-09-30T23:40:00Z");
        await HoldAtAsync(office, day.Yesterday, "Credit stop - check with accounts", "2026-10-01T08:00:00Z");
        await HoldAtAsync(office, day.Pending, "Wrong Location?", "2026-10-01T09:30:00Z");
        _app.Clock.UtcNow = Utc("2026-10-01T10:00:00Z");

        HeldOrderList held = await HeldAsync("");

        Assert.Equal((1, 3, Utc("2026-10-01T10:00:00Z")), (held.Page, held.Total, held.NowUtc));
        Assert.Equal([day.Tomorrow, day.Yesterday, day.Pending], held.Orders.Select(order => order.Id));
        Assert.Equal(new HeldOrderItem(day.Yesterday, OrderViewContract.Reference(day.Yesterday), "Murphy's Pharmacy, Arklow",
            "Credit stop - check with accounts", Utc("2026-10-01T08:00:00Z")), held.Orders[1]);
        Assert.Empty((await HeldAsync("?page=2")).Orders);
    }

    [Fact]
    public async Task Should_ListNothing_When_NoOrderIsHeld()
    {
        Day day = await SeedDayAsync();
        using HttpClient office = HeadOffice();
        await HoldAtAsync(office, day.Pending, "Credit stop", "2026-10-01T08:00:00Z");
        Assert.Equal(HttpStatusCode.NoContent, (await office.PostAsync(OrderViewContract.ReleasePath(day.Pending), null)).StatusCode);

        HeldOrderList held = await HeldAsync("");

        Assert.Equal(0, held.Total);
        Assert.Empty(held.Orders);
    }

    [Fact]
    public async Task Should_RefuseTheHeldList_When_TheCallerIsNotHeadOffice()
    {
        foreach (string role in new[] { BusinessRoles.FieldSalesperson, BusinessRoles.SalesManager })
        {
            using HttpClient other = _app.ClientAs("someone", [role]);
            using HttpResponseMessage response = await other.GetAsync(OrderViewContract.HeldPath);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    private async Task HoldAtAsync(HttpClient office, Guid order, string note, string at)
    {
        _app.Clock.UtcNow = Utc(at);
        using HttpResponseMessage response = await office.PostAsJsonAsync(OrderViewContract.HoldPath(order), new OrderHoldRequest(note));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<HeldOrderList> HeldAsync(string query)
    {
        using HttpClient office = HeadOffice();
        using HttpResponseMessage response = await office.GetAsync(OrderViewContract.HeldPath + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HeldOrderList>())!;
    }
}
