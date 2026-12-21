using System.Text.Json;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>How recording a despatch ended: saved, the order unknown, the order not Accepted, the entry refused (with its
/// problems), or lost to another despatch saved first.</summary>
public enum OrderDespatchOutcome { Made, Missing, NotAllowed, Invalid, Changed }

public sealed record OrderDespatchResult(OrderDespatchOutcome Outcome, IReadOnlyDictionary<string, string> Problems)
{
    public static OrderDespatchResult Of(OrderDespatchOutcome outcome) => new(outcome, new Dictionary<string, string>());
}

/// <summary>An order as despatch recording reads it: its status, the business day it was accepted, today, its lines still to supply
/// with what has been sent against each, and the number of the last despatch that was read with them (0 for none).</summary>
public sealed record OrderDespatchState(OrderLifecycleStatus Status, DateOnly? AcceptedOn, DateOnly Today, OrderFulfilment Fulfilment,
    int LastNumber);

/// <summary>Records what the warehouse sent against an Accepted order (T-7.3.1, H-03), as many times as needed.</summary>
/// <remarks>
/// A despatch is checked against the despatches already saved and saved under the next number for its order. Two despatches
/// recorded at once both take that number; the database's key refuses the second, which answers
/// <see cref="OrderDespatchOutcome.Changed"/> so the person sees the order as it is now. So a line's outstanding quantity never
/// goes below zero and always agrees with its history. A warehouse feed would record through <see cref="RecordAsync"/> too.
/// </remarks>
public sealed partial class OrderDespatches(OrderingDbContext db, OrderCutOffSchedule schedule, TimeProvider clock, ILogger<OrderDespatches> logger)
{
    /// <summary>The order's despatch state, or empty for an unknown order.</summary>
    public async Task<OrderDespatchState?> ReadAsync(Guid id, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Where(item => item.Id == id)
            .Join(db.ReceivedWork, item => item.Id, work => work.Id, (item, work) => new { item.Status, item.AcceptedUtc, work.Body })
            .SingleOrDefaultAsync(ct);
        if (order is null) return null;
        OrderDespatch[] despatches = await db.Despatches.AsNoTracking().Include(despatch => despatch.Lines)
            .Where(despatch => despatch.OrderId == id).ToArrayAsync(ct);
        // A line removed at acceptance is never sent, so it is neither offered nor outstanding (WI-080 D10).
        HashSet<Guid> removed = [.. await db.OrderRemovedLines.AsNoTracking().Where(line => line.OrderId == id)
            .Select(line => line.LineId).ToArrayAsync(ct)];
        return new OrderDespatchState(order.Status, order.AcceptedUtc is { } accepted ? BusinessDay(accepted) : null,
            BusinessDay(clock.GetUtcNow()), OrderFulfilment.From(OrderRemovedLine.Supplied(Lines(order.Body), removed), despatches),
            despatches.Length == 0 ? 0 : despatches.Max(despatch => despatch.Number));
    }

    public async Task<OrderDespatchResult> RecordAsync(Guid id, DespatchEntry entry, OrderDespatchSource source, string recordedBy,
        CancellationToken ct)
    {
        try
        {
            OrderDespatchState? state = await ReadAsync(id, ct);
            if (state is null) return OrderDespatchResult.Of(OrderDespatchOutcome.Missing);
            if (state is not { Status: OrderLifecycleStatus.Accepted, AcceptedOn: { } acceptedOn })
                return OrderDespatchResult.Of(OrderDespatchOutcome.NotAllowed);
            IReadOnlyDictionary<string, string> problems = state.Fulfilment.Problems(entry, acceptedOn, state.Today);
            if (problems.Count > 0) return new OrderDespatchResult(OrderDespatchOutcome.Invalid, problems);

            // Numbered after the despatches the entry was checked against, never a later read: if another despatch was saved
            // since, it holds this number and the save fails.
            int last = state.LastNumber;
            db.Despatches.Add(OrderFulfilment.Despatch(id, last, entry, clock.GetUtcNow(), source, recordedBy));
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException error) when (SqlServerErrors.IsUniqueViolation(error))
            {
                return OrderDespatchResult.Of(OrderDespatchOutcome.Changed); // Another despatch for this order was saved first.
            }
            LogDespatchRecorded(logger, last + 1, id, recordedBy);
            return OrderDespatchResult.Of(OrderDespatchOutcome.Made);
        }
        finally { db.ChangeTracker.Clear(); }
    }

    private DateOnly BusinessDay(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, schedule.TimeZone).DateTime);

    private static IReadOnlyList<OrderLine> Lines(string body) =>
        JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)?.Lines ?? [];

    [LoggerMessage(Level = LogLevel.Information, Message = "Despatch {Number} recorded against order {OrderId} by {Actor}.")]
    private static partial void LogDespatchRecorded(ILogger logger, int number, Guid orderId, string actor);
}
