using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 6, R3: Operations see the releases that aren't confirmed, refused ones first, and send a
// refused one again under the same release id.
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class OrderReleaseApiTests(TabletSnapshotFixture fixture) : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        await _app.ResetAsync();
        _initialized = true;
    }

    public Task DisposeAsync() => _initialized ? _app.ResetAsync() : Task.CompletedTask;

    [Fact]
    public async Task Should_ListRefusedReleasesFirstWithoutConfirmedOnes_When_HeadOfficeLooks()
    {
        OrderReleaseRequest waiting = await ReleaseAsync();
        OrderReleaseRequest refused = await ReleaseAsync(new(WarehouseSendOutcome.Rejected, Failure: "Unknown product P-1"));
        await ReleaseAsync(new(WarehouseSendOutcome.Confirmed, "WH-9"));
        using HttpClient headOffice = _app.ClientAs("niamh", [BusinessRoles.HeadOfficeUser]);

        OrderReleaseListItem[] listed = (await headOffice.GetFromJsonAsync<OrderReleaseListItem[]>(OrderReleaseContract.ReleasesPath))!;

        Assert.Equal([(refused.Id, OrderReleaseContract.Rejected), (waiting.Id, OrderReleaseContract.Pending)],
            listed.Select(item => (item.ReleaseId, item.Status)));
        Assert.Equal((refused.OrderId, 1, "Unknown product P-1"), (listed[0].OrderId, listed[0].Attempts, listed[0].LastFailure));
    }

    [Fact]
    public async Task Should_SendTheSameReleaseAgainAndRecordWhoAsked_When_HeadOfficeReplaysARefusedRelease()
    {
        OrderReleaseRequest refused = await ReleaseAsync(new(WarehouseSendOutcome.Rejected, Failure: "Unknown product P-1"));
        using HttpClient headOffice = _app.ClientAs("niamh", [BusinessRoles.HeadOfficeUser]);

        using HttpResponseMessage replayed = await headOffice.PostAsync(OrderReleaseContract.ReplayPath(refused.Id), null);
        using HttpResponseMessage again = await headOffice.PostAsync(OrderReleaseContract.ReplayPath(refused.Id), null);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Conflict), (replayed.StatusCode, again.StatusCode));
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        OrderReleaseRequest pending = await db.ReleaseRequests.AsNoTracking().SingleAsync();
        Assert.Equal((refused.Id, refused.Body, OrderReleaseStatus.Pending, 0, (DateTimeOffset?)null),
            (pending.Id, pending.Body, pending.Status, pending.Attempts, pending.RejectedUtc));
        OrderReleaseLogEntry replay = await db.ReleaseLog.AsNoTracking().SingleAsync(entry => entry.Kind == OrderReleaseLogKind.Replayed);
        Assert.Equal("niamh", replay.Actor);
    }

    [Fact]
    public async Task Should_RefuseToReplay_When_TheReleaseIsUnknownOrNotRefused()
    {
        OrderReleaseRequest waiting = await ReleaseAsync();
        using HttpClient headOffice = _app.ClientAs("niamh", [BusinessRoles.HeadOfficeUser]);

        using HttpResponseMessage unknown = await headOffice.PostAsync(OrderReleaseContract.ReplayPath(Guid.NewGuid()), null);
        using HttpResponseMessage notRefused = await headOffice.PostAsync(OrderReleaseContract.ReplayPath(waiting.Id), null);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.Conflict), (unknown.StatusCode, notRefused.StatusCode));
    }

    [Theory]
    [InlineData(BusinessRoles.FieldSalesperson)]
    [InlineData(BusinessRoles.SalesManager)]
    public async Task Should_KeepReleasesFromOtherStaff_When_TheyAreNotHeadOffice(string role)
    {
        OrderReleaseRequest refused = await ReleaseAsync(new(WarehouseSendOutcome.Rejected, Failure: "Unknown product P-1"));
        using HttpClient staff = _app.ClientAs("colm", [role]);

        using HttpResponseMessage list = await staff.GetAsync(OrderReleaseContract.ReleasesPath);
        using HttpResponseMessage replay = await staff.PostAsync(OrderReleaseContract.ReplayPath(refused.Id), null);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (list.StatusCode, replay.StatusCode));
    }

    // An order received and accepted through the API's own services, with its release after the given attempt, if any.
    private async Task<OrderReleaseRequest> ReleaseAsync(WarehouseSendResult? attempt = null)
    {
        Guid id = Guid.NewGuid();
        await using (AsyncServiceScope receiving = _app.Api.Services.CreateAsyncScope())
        {
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(OrderingTestSupport.Order(id), OrderJsonContext.Default.TabletOrder);
            await receiving.ServiceProvider.GetRequiredService<TabletWorkReceiver>().ReceiveOrderAsync(id, "colm", body, CancellationToken.None);
            // Acceptance is off in the test host, so give the order a cut-off that has already passed.
            await receiving.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.Where(order => order.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(order => order.DueUtc, _app.Clock.GetUtcNow().AddHours(-1)));
        }
        await using (AsyncServiceScope accepting = _app.Api.Services.CreateAsyncScope())
            Assert.Equal(1, (await accepting.ServiceProvider.GetRequiredService<OrderAcceptance>().RunAsync(CancellationToken.None)).Accepted);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        OrderReleaseRequest release = await db.ReleaseRequests.SingleAsync(request => request.OrderId == id);
        if (attempt is not null)
        {
            db.ReleaseLog.Add(release.Record(attempt, _app.Clock.GetUtcNow()));
            await db.SaveChangesAsync();
        }
        return release;
    }
}
