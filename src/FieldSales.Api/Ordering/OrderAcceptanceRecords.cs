using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Ordering;

/// <summary>What is recorded with an order when it is accepted, at its cut-off (T-7.1.1) or on release from hold (H2.9). A line
/// whose product can no longer be supplied is removed with its reason (T-8.4.1, BR-NEW-001), every other line goes to the
/// warehouse in one release, and the order's notes are recorded (T-7.4.1). Nothing is saved here: the caller saves it all with the
/// acceptance in one transaction.</summary>
public sealed partial class OrderAcceptanceRecords(OrderingDbContext db, IOrderProductAvailability availability, OrderAnnotations annotations,
    ILogger<OrderAcceptanceRecords> logger)
{
    /// <summary>Adds the accepted <paramref name="order"/>'s removed lines, release and notes to the context, unsaved.</summary>
    /// <returns>The release, or null when every line was removed and nothing is left to send (WI-080 D2).</returns>
    /// <remarks>If the catalogue can't be read this throws before anything is added, so the order is not accepted now and is
    /// tried again (WI-080 D8): a release can't be recalled once sent.</remarks>
    public async Task<OrderReleaseRequest?> AddAsync(ReceivedOrder order, string receivedBody, DateTimeOffset now, CancellationToken ct)
    {
        TabletOrder captured = OrderReleaseRequest.Captured(order, receivedBody);
        IReadOnlyDictionary<Guid, ProductAvailabilityFacts> products =
            await availability.ReadAsync([.. captured.Lines.Select(line => line.ProductId).Distinct()], ct);

        return await AddCoreAsync(order, captured, products,
            await annotations.AnnotateAsync(new OrderAnnotationContext(order, captured), now, ct), now);
    }

    internal Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAvailabilityAsync(IReadOnlyCollection<Guid> products, CancellationToken ct) =>
        availability.ReadAsync(products, ct);

    internal Task<OrderAnnotationBatch> PrepareAnnotationsAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct) =>
        annotations.PrepareBatchAsync(orders, ct);

    internal async Task<OrderReleaseRequest?> AddAsync(ReceivedOrder order, TabletOrder captured,
        IReadOnlyDictionary<Guid, ProductAvailabilityFacts> products, OrderAnnotationBatch annotationBatch, DateTimeOffset now,
        CancellationToken ct) =>
        await AddCoreAsync(order, captured, products,
            await annotationBatch.AnnotateAsync(new OrderAnnotationContext(order, captured), now, ct), now);

    private Task<OrderReleaseRequest?> AddCoreAsync(ReceivedOrder order, TabletOrder captured,
        IReadOnlyDictionary<Guid, ProductAvailabilityFacts> products, IReadOnlyList<OrderAnnotation> notes, DateTimeOffset now)
    {
        List<OrderLine> supplied = [];
        foreach (OrderLine line in captured.Lines)
        {
            if (!products.TryGetValue(line.ProductId, out ProductAvailabilityFacts? facts))
            {
                // WI-080 D9: nothing says the product is gone, so the line is sent.
                LogUnknownProductLineSent(logger, order.Id, line.Id, line.ProductId);
                supplied.Add(line);
            }
            else if (OrderRemovedLine.ReasonToRemove(facts) is { } reason)
                db.OrderRemovedLines.Add(OrderRemovedLine.Of(order.Id, line, reason, now));
            else
                supplied.Add(line);
        }

        OrderReleaseRequest? release = supplied.Count > 0 ? OrderReleaseRequest.For(order, supplied) : null;
        if (release is not null) db.ReleaseRequests.Add(release);
        // T-7.4.1: the notes that apply are recorded with the acceptance and never worked out again.
        db.OrderAnnotations.AddRange(notes);
        if (supplied.Count < captured.Lines.Count)
            LogOrderLinesRemovedAtAcceptance(logger, order.Id, captured.Lines.Count - supplied.Count, captured.Lines.Count);
        return Task.FromResult(release);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Order {OrderId} line {LineId} is on product {ProductId}, which the catalogue doesn't know; the line is sent.")]
    private static partial void LogUnknownProductLineSent(ILogger logger, Guid orderId, Guid lineId, Guid productId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Order {OrderId}: {Removed} of {Lines} lines removed at acceptance because their products can no longer be supplied.")]
    private static partial void LogOrderLinesRemovedAtAcceptance(ILogger logger, Guid orderId, int removed, int lines);
}
