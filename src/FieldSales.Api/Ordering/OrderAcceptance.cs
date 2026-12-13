using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>What one acceptance run did.</summary>
public sealed record OrderAcceptanceRun(int Scheduled, int Accepted, int AlreadyAccepted, int Failed);

/// <summary>Accepts every Pending order whose cut-off has passed, without a person (T-7.1.1, BR-NEW-009).</summary>
/// <remarks>
/// Each order is accepted in its own transaction with its lifecycle step and its warehouse release, so one order that
/// can't be accepted stays Pending and never holds up the rest. A run after an outage accepts the overdue orders, keeping
/// both their cut-off and the time they were actually accepted. Runs may overlap: an order is accepted only from Pending,
/// and an order has one acceptance step and one release, so a second run finds it already accepted. What else is recorded with an
/// acceptance (removed lines, the release and the order's notes) is <see cref="OrderAcceptanceRecords"/>.
/// </remarks>
public sealed class OrderAcceptance(OrderingDbContext db, OrderCutOffSchedule cutOffs, OrderAcceptanceRecords records, TimeProvider clock,
    ILogger<OrderAcceptance> logger)
{
    public async Task<OrderAcceptanceRun> RunAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
        // Orders received while acceptance was off, or before cut-offs existed, wait for the first cut-off from now on
        // (WI-067 D4.1), so switching acceptance on never releases a backlog at once.
        DateTimeOffset next = cutOffs.NextAfter(now);
        int scheduled = await db.Orders.Where(order => order.Status == OrderLifecycleStatus.Pending && order.DueUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(order => order.DueUtc, next), ct);
        if (scheduled > 0) logger.LogInformation("{Count} Pending orders without a cut-off were given {CutOffUtc}.", scheduled, next);

        List<Guid> due = await db.Orders.AsNoTracking()
            .Where(order => order.Status == OrderLifecycleStatus.Pending && order.DueUtc <= now)
            .OrderBy(order => order.DueUtc).ThenBy(order => order.Id).Select(order => order.Id).ToListAsync(ct);
        int accepted = 0, already = 0, failed = 0;
        foreach (Guid id in due)
        {
            try
            {
                if (await AcceptAsync(id, now, ct)) accepted++;
                else already++;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failed++;
                logger.LogError(error, "Order {OrderId} could not be accepted at its cut-off and stays Pending.", id);
            }
            finally { db.ChangeTracker.Clear(); }
        }
        if (due.Count > 0)
            logger.LogInformation("Acceptance at {RunUtc}: {Accepted} accepted, {AlreadyAccepted} already accepted, {Failed} failed.",
                now, accepted, already, failed);
        return new OrderAcceptanceRun(scheduled, accepted, already, failed);
    }

    // True when this run accepted the order; false when another run already had.
    private async Task<bool> AcceptAsync(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        ReceivedOrder order = await db.Orders.SingleAsync(item => item.Id == id, ct);
        if (order.Status != OrderLifecycleStatus.Pending) return false;
        string body = await db.ReceivedWork.AsNoTracking().Where(work => work.Id == id).Select(work => work.Body).SingleAsync(ct);
        int last = await db.OrderLifecycleEvents.Where(step => step.OrderId == id).MaxAsync(step => (int?)step.Sequence, ct) ?? 0;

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
            return false; // Another run accepted it first.
        }
        if (release is null)
            logger.LogInformation("Order {OrderId} accepted at {AcceptedUtc} for its {CutOffUtc} cut-off with every line removed; nothing is sent.",
                id, order.AcceptedUtc, order.DueUtc);
        else
            logger.LogInformation("Order {OrderId} accepted at {AcceptedUtc} for its {CutOffUtc} cut-off; release {ReleaseId} is waiting to be sent.",
                id, order.AcceptedUtc, order.DueUtc, release.Id);
        return true;
    }
}
