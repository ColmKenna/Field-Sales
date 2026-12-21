using System.Runtime.ExceptionServices;
using FieldSales.Api.TabletSync;
using FieldSales.Ordering.Contracts;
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
    internal const int ChunkSize = 100;

    private enum Outcome { Accepted, AlreadyDone, Held }

    private sealed record DueOrder(ReceivedOrder Order, string Body, string RepSubject, int LastSequence);
    private sealed record ParsedDueOrder(DueOrder Due, TabletOrder? Captured, Exception? ParseError);

    public async Task<OrderAcceptanceRun> RunAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
        // Orders received while acceptance was off, or before cut-offs existed, wait for the first cut-off from now on
        // (WI-067 D4.1), so switching acceptance on never releases a backlog at once.
        DateTimeOffset next = cutOffs.NextAfter(now);
        int scheduled = await db.Orders.Where(order => order.Status == OrderLifecycleStatus.Pending && order.DueUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(order => order.DueUtc, next), ct);
        if (scheduled > 0) LogOrdersScheduled(logger, scheduled, next);

        int accepted = 0, already = 0, failed = 0, held = 0, seen = 0;
        DateTimeOffset? lastDueUtc = null;
        Guid lastId = Guid.Empty;

        while (true)
        {
            IQueryable<ReceivedOrder> dueQuery = db.Orders.AsNoTracking()
                .Where(order => order.Status == OrderLifecycleStatus.Pending && order.DueUtc <= now);
            if (lastDueUtc is { } cursorDue)
                dueQuery = dueQuery.Where(order => order.DueUtc > cursorDue || (order.DueUtc == cursorDue && order.Id.CompareTo(lastId) > 0));

            List<DueOrder> chunk = await dueQuery
                .OrderBy(order => order.DueUtc).ThenBy(order => order.Id)
                .Take(ChunkSize + 1)
                .Join(db.ReceivedWork.AsNoTracking(), order => order.Id, work => work.Id,
                    (order, work) => new DueOrder(
                        order,
                        work.Body,
                        work.RepSubject,
                        db.OrderLifecycleEvents.Where(step => step.OrderId == order.Id).Max(step => (int?)step.Sequence) ?? 0))
                .ToListAsync(ct);

            if (chunk.Count == 0) break;

            bool hasMore = chunk.Count > ChunkSize;
            if (hasMore) chunk.RemoveAt(ChunkSize);

            DueOrder tail = chunk[^1];
            lastDueUtc = tail.Order.DueUtc;
            lastId = tail.Order.Id;
            seen += chunk.Count;

            List<ParsedDueOrder> parsed = new(chunk.Count);
            List<OrderAnnotationContext> validContexts = [];
            HashSet<Guid> distinctProducts = [];
            foreach (DueOrder due in chunk)
            {
                try
                {
                    TabletOrder captured = OrderReleaseRequest.Captured(due.Order, due.Body);
                    parsed.Add(new ParsedDueOrder(due, captured, null));
                    validContexts.Add(new OrderAnnotationContext(due.Order, captured));
                    foreach (OrderLine line in captured.Lines)
                        distinctProducts.Add(line.ProductId);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    parsed.Add(new ParsedDueOrder(due, null, error));
                }
            }

            IReadOnlyDictionary<Guid, ProductAvailabilityFacts>? availability = null;
            Exception? availabilityError = null;
            if (distinctProducts.Count > 0)
            {
                try
                {
                    availability = await records.ReadAvailabilityAsync(distinctProducts, ct);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    availabilityError = error;
                }
            }

            OrderAnnotationBatch? annotationBatch = availabilityError is null && validContexts.Count > 0
                ? await records.PrepareAnnotationsAsync(validContexts, ct)
                : null;

            foreach (ParsedDueOrder item in parsed)
            {
                if (item.ParseError is not null)
                {
                    failed++;
                    LogOrderAcceptanceFailed(logger, item.ParseError, item.Due.Order.Id);
                    continue;
                }

                try
                {
                    switch (await AcceptAsync(item.Due, item.Captured!, availability, availabilityError, annotationBatch, now, ct))
                    {
                        case Outcome.Accepted: accepted++; break;
                        case Outcome.Held: held++; break;
                        default: already++; break;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    failed++;
                    LogOrderAcceptanceFailed(logger, error, item.Due.Order.Id);
                }
                finally { db.ChangeTracker.Clear(); }
            }

            if (!hasMore) break;
        }

        if (seen > 0)
            LogAcceptanceRunSummary(logger, now, accepted, already, held, failed);
        return new OrderAcceptanceRun(scheduled, accepted, already, failed, held);
    }

    private async Task<Outcome> AcceptAsync(DueOrder due, TabletOrder captured,
        IReadOnlyDictionary<Guid, ProductAvailabilityFacts>? availability, Exception? availabilityError,
        OrderAnnotationBatch? annotationBatch, DateTimeOffset now, CancellationToken ct)
    {
        ReceivedOrder order = due.Order;
        if (order.Status != OrderLifecycleStatus.Pending) return Outcome.AlreadyDone;
        db.Orders.Attach(order);

        if (order.ReceiveCheckedUtc is null)
        {
            CapturedWorkVerdict verdict = await check.CheckOrderAsync(due.RepSubject, captured, ct);
            order.MarkReceiveChecked(now);
            if (verdict.Outcome != CapturedWorkOutcome.Passed)
                return await HoldAsync(order, verdict, due.LastSequence, now, ct);
        }

        if (availabilityError is not null)
            ExceptionDispatchInfo.Capture(availabilityError).Throw();

        order.Accept(now);
        db.OrderLifecycleEvents.Add(OrderLifecycleEvent.Accepted(order, due.LastSequence));
        OrderReleaseRequest? release = await records.AddAsync(order, captured, availability!, annotationBatch!, now, ct);
        try
        {
            // One SaveChanges is one transaction: the acceptance, its step and its records are kept together or not at all.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || SqlServerErrors.IsUniqueViolation(error))
        {
            return Outcome.AlreadyDone; // Another run accepted it first.
        }
        annotationBatch!.OnAccepted(new OrderAnnotationContext(order, captured));
        if (release is null)
            LogOrderAcceptedAllLinesRemoved(logger, order.Id, order.AcceptedUtc, order.DueUtc);
        else
            LogOrderAcceptedWithRelease(logger, order.Id, order.AcceptedUtc, order.DueUtc, release.Id);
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
