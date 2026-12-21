using System.Security.Claims;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>Head office's view of releases to the warehouse that aren't confirmed (T-7.1.1): list them, refused ones first,
/// and send a refused one again under the same release id once its cause is corrected. Head Office Users only.</summary>
public static partial class OrderReleaseEndpoints
{
    public const string Policy = "HeadOfficeOrdering";

    public static void MapOrderReleaseEndpoints(this WebApplication app)
    {
        RouteGroupBuilder releases = app.MapGroup(OrderReleaseContract.ReleasesPath).RequireAuthorization(Policy);
        releases.MapGet("/", ListAsync);
        releases.MapPost("/{id:guid}/replay", ReplayAsync);
    }

    private static async Task<OrderReleaseListItem[]> ListAsync(OrderingDbContext db, CancellationToken cancellationToken) =>
        await db.ReleaseRequests.AsNoTracking()
            .Where(request => request.Status != OrderReleaseStatus.Confirmed)
            .OrderByDescending(request => request.Status == OrderReleaseStatus.Rejected)
            .ThenBy(request => request.CreatedUtc).ThenBy(request => request.Id)
            .Take(OrderReleaseContract.ListLimit)
            .Select(request => new OrderReleaseListItem(request.Id, request.OrderId,
                request.Status == OrderReleaseStatus.Rejected ? OrderReleaseContract.Rejected : OrderReleaseContract.Pending,
                request.CreatedUtc, request.Attempts, request.LastAttemptUtc, request.NextAttemptUtc, request.LastFailure))
            .ToArrayAsync(cancellationToken);

    private static async Task<IResult> ReplayAsync(Guid id, ClaimsPrincipal user, OrderingDbContext db, TimeProvider clock,
        ILogger<OrderReleaseRequest> logger, CancellationToken cancellationToken)
    {
        OrderReleaseRequest? request = await db.ReleaseRequests.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (request is null) return Results.NotFound();
        if (request.Status != OrderReleaseStatus.Rejected) return NotRefused();
        string actor = user.GetStaffSubject()!;
        db.ReleaseLog.Add(request.Replay(clock.GetUtcNow(), actor));
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { return NotRefused(); } // Replayed by someone else a moment ago.
        LogReleaseReplayed(logger, request.Id, request.OrderId, actor);
        return Results.NoContent();
    }

    private static IResult NotRefused() =>
        Results.Problem("Only a release the warehouse refused can be sent again.", statusCode: StatusCodes.Status409Conflict);

    [LoggerMessage(Level = LogLevel.Information, Message = "Release {ReleaseId} of order {OrderId} replayed by {Actor}.")]
    private static partial void LogReleaseReplayed(ILogger logger, Guid releaseId, Guid orderId, string actor);
}
