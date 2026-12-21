using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>How a decision on an order ended: made, the order unknown, not allowed in the order's state, or lost to another
/// writer (the cut-off or another person) that moved the order first.</summary>
public enum OrderDecisionOutcome { Made, Missing, NotAllowed, Changed }

/// <summary>Head office's hand decisions on an order before its cut-off (T-7.2.1, H2.9): Hold, Reject and Release.</summary>
/// <remarks>
/// Each decision saves the order, its lifecycle step and, for a release, its warehouse release in one transaction. The
/// order's status is a concurrency token, so a decision and the acceptance job can't both move the same Pending order: the
/// second save fails, and a hold that succeeded can never be followed by an acceptance at the cut-off.
/// </remarks>
public sealed partial class OrderDecisions(OrderingDbContext db, OrderAcceptanceRecords records, TimeProvider clock, ILogger<OrderDecisions> logger)
{
    public Task<OrderDecisionOutcome> HoldAsync(Guid id, string note, string actor, CancellationToken ct) =>
        DecideAsync(id, OrderLifecycleStatus.Pending, actor, (order, now) => order.Hold(note, actor, now), ct);

    public Task<OrderDecisionOutcome> RejectAsync(Guid id, string reason, string actor, CancellationToken ct) =>
        DecideAsync(id, null, actor, (order, now) => order.Reject(reason, actor, now), ct);

    public Task<OrderDecisionOutcome> ReleaseAsync(Guid id, string actor, CancellationToken ct) =>
        DecideAsync(id, OrderLifecycleStatus.Held, actor, (order, now) => order.Release(now), ct);

    /// <summary>The actions allowed on an order in <paramref name="status"/>.</summary>
    public static IReadOnlyList<string> Actions(OrderLifecycleStatus status) => status switch
    {
        OrderLifecycleStatus.Pending => [OrderViewContract.Hold, OrderViewContract.Reject],
        OrderLifecycleStatus.Held => [OrderViewContract.Release, OrderViewContract.Reject],
        _ => []
    };

    // `from` is the one status the decision is made from; empty for Reject, which Pending and Held both allow.
    private async Task<OrderDecisionOutcome> DecideAsync(Guid id, OrderLifecycleStatus? from, string actor,
        Action<ReceivedOrder, DateTimeOffset> decide, CancellationToken ct)
    {
        try
        {
            ReceivedOrder? order = await db.Orders.SingleOrDefaultAsync(item => item.Id == id, ct);
            if (order is null) return OrderDecisionOutcome.Missing;
            OrderLifecycleStatus before = order.Status;
            if (from is { } only ? before != only : before is not (OrderLifecycleStatus.Pending or OrderLifecycleStatus.Held))
                return OrderDecisionOutcome.NotAllowed;

            DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
            int last = await db.OrderLifecycleEvents.Where(step => step.OrderId == id).MaxAsync(step => (int?)step.Sequence, ct) ?? 0;
            decide(order, now);
            db.OrderLifecycleEvents.Add(OrderLifecycleEvent.ByHeadOffice(order, last, before, actor, now));
            if (order.Status == OrderLifecycleStatus.Accepted)
            {
                string body = await db.ReceivedWork.AsNoTracking().Where(work => work.Id == id).Select(work => work.Body).SingleAsync(ct);
                // A release is an acceptance, so it records what the cut-off would: removed lines, the release and the order's
                // notes (T-7.4.1, WI-073 Q5, WI-080 D4).
                await records.AddAsync(order, body, now, ct);
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || SqlServerErrors.IsUniqueViolation(error))
            {
                return OrderDecisionOutcome.Changed; // The cut-off or another person moved the order first.
            }
            LogOrderDecisionMade(logger, id, before, order.Status, actor);
            return OrderDecisionOutcome.Made;
        }
        finally { db.ChangeTracker.Clear(); }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Order {OrderId} moved from {From} to {To} by {Actor}.")]
    private static partial void LogOrderDecisionMade(ILogger logger, Guid orderId, OrderLifecycleStatus from, OrderLifecycleStatus to, string actor);
}
