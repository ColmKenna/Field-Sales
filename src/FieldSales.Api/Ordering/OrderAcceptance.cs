using FieldSales.Api.TabletSync;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>What one acceptance run did. <paramref name="Held"/> counts orders received before uploads were checked that the
/// check held at their cut-off instead of accepting.</summary>
public sealed record OrderAcceptanceRun(int Scheduled, int Accepted, int AlreadyAccepted, int Failed, int Held = 0);

/// <summary>Accepts every Pending order whose cut-off has passed, without a person (T-7.1.1, BR-NEW-009).</summary>
/// <remarks>
/// Each order is accepted in its own transaction with its lifecycle step and its warehouse release, so one order that
/// can't be accepted stays Pending and never holds up the rest. A run after an outage accepts the overdue orders, keeping
/// both their cut-off and the time they were actually accepted. Runs may overlap: an order is accepted only from Pending,
/// and an order has one acceptance step and one release, so a second run finds it already accepted. What else is recorded with an
/// acceptance (removed lines, the release and the order's notes) is <see cref="OrderAcceptanceRecords"/>.
/// <para>An order received before uploads were judged against the rep's snapshot (it has no <c>ReceiveCheckedUtc</c>) is judged
/// here first, by the same check. Anything the check would have refused or held at receipt holds it for head office instead of
/// releasing it to the warehouse: it was already received, so it can't be refused.</para>
/// </remarks>
public sealed partial class OrderAcceptance(OrderingDbContext db, OrderCutOffSchedule cutOffs, OrderAcceptanceRecords records, ICapturedWorkCheck check,
    TimeProvider clock, ILogger<OrderAcceptance> logger)
{
    private enum Outcome { Accepted, AlreadyDone, Held }

    public async Task<OrderAcceptanceRun> RunAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
        // Orders received while acceptance was off, or before cut-offs existed, wait for the first cut-off from now on
        // (WI-067 D4.1), so switching acceptance on never releases a backlog at once.
        DateTimeOffset next = cutOffs.NextAfter(now);
        int scheduled = await db.Orders.Where(order => order.Status == OrderLifecycleStatus.Pending && order.DueUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(order => order.DueUtc, next), ct);
        if (scheduled > 0) LogOrdersScheduled(logger, scheduled, next);

        List<Guid> due = await db.Orders.AsNoTracking()
            .Where(order => order.Status == OrderLifecycleStatus.Pending && order.DueUtc <= now)
            .OrderBy(order => order.DueUtc).ThenBy(order => order.Id).Select(order => order.Id).ToListAsync(ct);
        int accepted = 0, already = 0, failed = 0, held = 0;
        foreach (Guid id in due)
        {
            try
            {
                switch (await AcceptAsync(id, now, ct))
                {
                    case Outcome.Accepted: accepted++; break;
                    case Outcome.Held: held++; break;
                    default: already++; break;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failed++;
                LogOrderAcceptanceFailed(logger, error, id);
            }
            finally { db.ChangeTracker.Clear(); }
        }
        if (due.Count > 0)
            LogAcceptanceRunSummary(logger, now, accepted, already, held, failed);
        return new OrderAcceptanceRun(scheduled, accepted, already, failed, held);
    }

    private async Task<Outcome> AcceptAsync(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        ReceivedOrder order = await db.Orders.SingleAsync(item => item.Id == id, ct);
        if (order.Status != OrderLifecycleStatus.Pending) return Outcome.AlreadyDone;
        var work = await db.ReceivedWork.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new { item.Body, item.RepSubject }).SingleAsync(ct);
        string body = work.Body;
        int last = await db.OrderLifecycleEvents.Where(step => step.OrderId == id).MaxAsync(step => (int?)step.Sequence, ct) ?? 0;

        if (order.ReceiveCheckedUtc is null)
        {
            CapturedWorkVerdict verdict = await check.CheckOrderAsync(work.RepSubject, OrderReleaseRequest.Captured(order, body), ct);
            order.MarkReceiveChecked(now);
            if (verdict.Outcome != CapturedWorkOutcome.Passed)
                return await HoldAsync(order, verdict, last, now, ct);
        }

        order.Accept(now);
        db.OrderLifecycleEvents.Add(OrderLifecycleEvent.Accepted(order, last));
        OrderReleaseRequest? release = await records.AddAsync(order, body, now, ct);
        try
        {
            // One SaveChanges is one transaction: the acceptance, its step and its records are kept together or not at all.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || SqlServerErrors.IsUniqueViolation(error))
        {
            return Outcome.AlreadyDone; // Another run accepted it first.
        }
        if (release is null)
            LogOrderAcceptedAllLinesRemoved(logger, id, order.AcceptedUtc, order.DueUtc);
        else
            LogOrderAcceptedWithRelease(logger, id, order.AcceptedUtc, order.DueUtc, release.Id);
        return Outcome.Accepted;
    }

    // Holds, rather than releases, an order the check finds fault with. A Location or product outside the rep's snapshot would
    // have been refused at receipt; a price it never offered would have been held. Either way head office decides now.
    private async Task<Outcome> HoldAsync(ReceivedOrder order, CapturedWorkVerdict verdict, int last, DateTimeOffset now,
        CancellationToken ct)
    {
        string advice = verdict.Outcome == CapturedWorkOutcome.Refused
            ? " Reject it unless the rep was entitled to it."
            : "";
        order.Hold($"Held at its cut-off. {verdict.Detail} It was received before uploads were checked against the rep's snapshot.{advice}",
            ReceivedOrder.CutOffCheckActor, now);
        db.OrderLifecycleEvents.Add(OrderLifecycleEvent.HeldAtCutOff(order, last));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || SqlServerErrors.IsUniqueViolation(error))
        {
            return Outcome.AlreadyDone; // Another run decided it first.
        }
        LogOrderHeldAtCutOff(logger, order.Id, order.DueUtc, verdict.Detail);
        return Outcome.Held;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} Pending orders without a cut-off were given {CutOffUtc}.")]
    private static partial void LogOrdersScheduled(ILogger logger, int count, DateTimeOffset cutOffUtc);

    [LoggerMessage(Level = LogLevel.Error, Message = "Order {OrderId} could not be accepted at its cut-off and stays Pending.")]
    private static partial void LogOrderAcceptanceFailed(ILogger logger, Exception error, Guid orderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Acceptance at {RunUtc}: {Accepted} accepted, {AlreadyAccepted} already accepted, {Held} held by the upload check, {Failed} failed.")]
    private static partial void LogAcceptanceRunSummary(ILogger logger, DateTimeOffset runUtc, int accepted, int alreadyAccepted, int held, int failed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Order {OrderId} accepted at {AcceptedUtc} for its {CutOffUtc} cut-off with every line removed; nothing is sent.")]
    private static partial void LogOrderAcceptedAllLinesRemoved(ILogger logger, Guid orderId, DateTimeOffset? acceptedUtc, DateTimeOffset? cutOffUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Order {OrderId} accepted at {AcceptedUtc} for its {CutOffUtc} cut-off; release {ReleaseId} is waiting to be sent.")]
    private static partial void LogOrderAcceptedWithRelease(ILogger logger, Guid orderId, DateTimeOffset? acceptedUtc, DateTimeOffset? cutOffUtc, Guid releaseId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Order {OrderId}, received before uploads were checked, was held at its {CutOffUtc} cut-off: {Detail}")]
    private static partial void LogOrderHeldAtCutOff(ILogger logger, Guid orderId, DateTimeOffset? cutOffUtc, string? detail);
}
