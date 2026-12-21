using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>What one sending run did.</summary>
public sealed record WarehouseReleaseRun(int Confirmed, int Retrying, int Rejected);

/// <summary>Sends each release whose next attempt is due to the warehouse and records how it ended (T-7.1.1).</summary>
/// <remarks>
/// A release is claimed before it is sent, so two senders never attempt it at once. If a sender stops between sending and
/// recording, the claim runs out and the release is sent again under the same id and body; the warehouse's de-duplication by
/// release id turns that into the original confirmation. Nothing is ever lost silently: every attempt is in the release log,
/// a transient failure is retried on its schedule, and a refusal waits for Operations.
/// </remarks>
public sealed partial class WarehouseReleaseSender(OrderingDbContext db, WarehouseReleaseClient warehouse, TimeProvider clock,
    ILogger<WarehouseReleaseSender> logger)
{
    /// <summary>How long a claimed attempt may take before another sender may try the release again. Longer than any
    /// configured warehouse timeout.</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(10);
    private const int BatchSize = 50;

    public async Task<WarehouseReleaseRun> RunAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
        var due = await db.ReleaseRequests.AsNoTracking()
            .Where(request => request.Status == OrderReleaseStatus.Pending && request.NextAttemptUtc <= now)
            .OrderBy(request => request.NextAttemptUtc).Take(BatchSize)
            .Select(request => new { request.Id, request.NextAttemptUtc }).ToListAsync(ct);
        int confirmed = 0, retrying = 0, rejected = 0;
        foreach (var candidate in due)
        {
            try
            {
                switch (await SendAsync(candidate.Id, candidate.NextAttemptUtc, ct))
                {
                    case WarehouseSendOutcome.Confirmed: confirmed++; break;
                    case WarehouseSendOutcome.Transient: retrying++; break;
                    case WarehouseSendOutcome.Rejected: rejected++; break;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // The claim runs out and the release is tried again under the same id.
                LogReleaseSendOrRecordFailed(logger, error, candidate.Id);
            }
            finally { db.ChangeTracker.Clear(); }
        }
        return new WarehouseReleaseRun(confirmed, retrying, rejected);
    }

    // Null when another sender claimed the release first.
    private async Task<WarehouseSendOutcome?> SendAsync(Guid id, DateTimeOffset seenNextAttempt, CancellationToken ct)
    {
        DateTimeOffset claimedUntil = clock.GetUtcNow().ToUniversalTime() + ClaimLease;
        int claimed = await db.ReleaseRequests
            .Where(request => request.Id == id && request.Status == OrderReleaseStatus.Pending && request.NextAttemptUtc == seenNextAttempt)
            .ExecuteUpdateAsync(set => set.SetProperty(request => request.NextAttemptUtc, claimedUntil), ct);
        if (claimed == 0) return null;

        OrderReleaseRequest request = await db.ReleaseRequests.SingleAsync(item => item.Id == id, ct);
        WarehouseSendResult result = await warehouse.SendAsync(request.Id, request.Body, ct);
        db.ReleaseLog.Add(request.Record(result, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        Log(request, result);
        return result.Outcome;
    }

    private void Log(OrderReleaseRequest request, WarehouseSendResult result)
    {
        switch (result.Outcome)
        {
            case WarehouseSendOutcome.Confirmed:
                LogReleaseConfirmed(logger, request.Id, request.OrderId, request.WarehouseReference);
                break;
            case WarehouseSendOutcome.Transient:
                LogReleaseRetrying(logger, request.Id, request.OrderId, request.Attempts, request.NextAttemptUtc, request.LastFailure);
                break;
            default:
                LogReleaseRefused(logger, request.Id, request.OrderId, request.LastFailure);
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Release {ReleaseId} could not be sent or recorded; it will be tried again.")]
    private static partial void LogReleaseSendOrRecordFailed(ILogger logger, Exception error, Guid releaseId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Release {ReleaseId} of order {OrderId} confirmed by the warehouse as {WarehouseReference}.")]
    private static partial void LogReleaseConfirmed(ILogger logger, Guid releaseId, Guid orderId, string? warehouseReference);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Release {ReleaseId} of order {OrderId} failed on attempt {Attempt} and will be retried at {NextAttemptUtc}: {Failure}")]
    private static partial void LogReleaseRetrying(ILogger logger, Guid releaseId, Guid orderId, int attempt, DateTimeOffset nextAttemptUtc, string? failure);

    [LoggerMessage(Level = LogLevel.Error, Message = "Release {ReleaseId} of order {OrderId} was refused by the warehouse and needs Operations: {Failure}")]
    private static partial void LogReleaseRefused(ILogger logger, Guid releaseId, Guid orderId, string? failure);
}
