using System.Net;
using System.Net.Http.Json;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;

namespace FieldSales.Api.Tests;

/// <summary>WI-070 (T-7.2.1) agreed scenarios A1, H2, H3, L2, R3 and P2 through the API: Hold, Reject and Release on the order
/// record, and Held orders in the list. The rules and the race are covered by OrderDecisionRulesTests and OrderDecisionTests.</summary>
public sealed partial class OrderViewApiTests
{
    [Fact] // A1
    public async Task Should_RefuseDecisions_When_TheCallerIsNotHeadOfficeOrTheOrderIsUnknown()
    {
        Day day = await SeedDayAsync();
        foreach (string role in new[] { BusinessRoles.FieldSalesperson, BusinessRoles.SalesManager })
        {
            using HttpClient other = _app.ClientAs("someone", [role]);
            Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(other, OrderViewContract.HoldPath(day.Pending), new OrderHoldRequest("Credit stop")));
            Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(other, OrderViewContract.RejectPath(day.Pending), new OrderRejectRequest("Account on hold")));
            Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(other, OrderViewContract.ReleasePath(day.Pending), null));
        }
        using HttpClient office = HeadOffice();
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(office, OrderViewContract.HoldPath(Guid.NewGuid()), new OrderHoldRequest("Credit stop")));
        Assert.Equal(OrderViewContract.Pending, (await RecordAsync(day.Pending)).Status);
    }

    [Fact] // H2, R3, H3 and L2 through the API
    public async Task Should_RefuseTheDecision_When_TheTextIsMissingOrTheOrderIsNotInAStateThatAllowsIt()
    {
        Day day = await SeedDayAsync();
        using HttpClient office = HeadOffice();

        using HttpResponseMessage blankNote = await office.PostAsJsonAsync(OrderViewContract.HoldPath(day.Pending), new OrderHoldRequest("  "));
        using HttpResponseMessage longReason = await office.PostAsJsonAsync(OrderViewContract.RejectPath(day.Pending),
            new OrderRejectRequest(new string('r', 201)));

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (blankNote.StatusCode, longReason.StatusCode));
        Assert.Equal(["The hold note is required."], (await blankNote.Content.ReadFromJsonAsync<ProblemErrors>())!.Errors["note"]);
        Assert.Equal(["The reason must be at most 200 characters."], (await longReason.Content.ReadFromJsonAsync<ProblemErrors>())!.Errors["reason"]);
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(office, OrderViewContract.HoldPath(day.Accepted), new OrderHoldRequest("Credit stop")));
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(office, OrderViewContract.ReleasePath(day.Pending), null));
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(office, OrderViewContract.RejectPath(day.Accepted), new OrderRejectRequest("Too late")));
        Assert.Equal(OrderViewContract.Pending, (await RecordAsync(day.Pending)).Status);
    }

    [Fact] // H1, R2 and L1 as the record shows them
    public async Task Should_ShowEachDecisionWithWhoAndWhenAndTheActionsLeft_When_HeadOfficeHoldsRejectsAndReleases()
    {
        _app.Staff.Name("orla", "Orla Byrne");
        Day day = await SeedDayAsync();
        using HttpClient office = HeadOffice();
        Assert.Equal([OrderViewContract.Hold, OrderViewContract.Reject], (await RecordAsync(day.Pending)).Actions);
        // An accepted order takes no hand decision; it can only have its despatches recorded (WI-072).
        Assert.Equal([OrderViewContract.Despatch], (await RecordAsync(day.Accepted)).Actions);

        _app.Clock.UtcNow = Utc("2026-10-01T13:00:00Z");
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.HoldPath(day.Pending), new OrderHoldRequest("Credit stop - check with accounts")));
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.HoldPath(day.NoCutOff), new OrderHoldRequest("Wrong Location?")));
        OrderRecord held = await RecordAsync(day.Pending);
        Assert.Equal((OrderViewContract.Held, new OrderDecisionRecord("Credit stop - check with accounts", "Orla Byrne", Utc("2026-10-01T13:00:00Z")),
                (decimal?)null),
            (held.Status, held.Hold, held.TotalAccepted));
        Assert.Equal([OrderViewContract.Release, OrderViewContract.Reject], held.Actions);

        _app.Clock.UtcNow = Utc("2026-10-01T13:30:00Z");
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.ReleasePath(day.Pending), null));
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.RejectPath(day.NoCutOff), new OrderRejectRequest("Account on hold")));
        OrderRecord released = await RecordAsync(day.Pending);
        OrderRecord rejected = await RecordAsync(day.NoCutOff);

        Assert.Equal((OrderViewContract.Accepted, (DateTimeOffset?)Utc("2026-10-01T13:30:00Z"), (decimal?)40.25m, "Credit stop - check with accounts"),
            (released.Status, released.AcceptedUtc, released.TotalAccepted, released.Hold!.Text));
        Assert.Equal([OrderViewContract.Despatch], released.Actions);
        Assert.Equal((OrderViewContract.Rejected, new OrderDecisionRecord("Account on hold", "Orla Byrne", Utc("2026-10-01T13:30:00Z"))),
            (rejected.Status, rejected.Rejection));
        Assert.Empty(rejected.Actions!);
    }

    [Fact] // P2 from the API
    public async Task Should_ListAndCountTheDaysHeldOrders_When_SomeAreHeld()
    {
        Day day = await SeedDayAsync();
        using HttpClient office = HeadOffice();
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(office, OrderViewContract.HoldPath(day.NoCutOff), new OrderHoldRequest("Credit stop")));

        OrderListPage pending = await ListAsync("");
        OrderListPage held = await ListAsync("?status=held");

        Assert.Equal([day.Pending], pending.Orders.Select(order => order.Id));
        Assert.Equal((1, 1), (pending.DayPending, pending.DayHeld));
        Assert.Equal([day.NoCutOff], held.Orders.Select(order => order.Id));
        Assert.Equal((OrderViewContract.Held, 1, 3), (held.Status, held.Matching, held.DayOrders));
        Assert.Empty(await IdsAsync("?status=Rejected"));
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string path, object? body)
    {
        using HttpResponseMessage response = body is null ? await client.PostAsync(path, null) : await client.PostAsJsonAsync(path, body);
        return response.StatusCode;
    }

    private sealed record ProblemErrors(Dictionary<string, string[]> Errors);
}