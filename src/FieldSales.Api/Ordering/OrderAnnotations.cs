using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Ordering;

/// <summary>How consequential each kind of annotation is: lower comes first under "Notes on this order" (H2.7, WI-073 Q3). Later
/// annotators keep or adjust their own rank.</summary>
public static class OrderAnnotationRank
{
    public const int Oversold = 10;
    public const int UnavailableLine = 20;
    public const int Prospect = 30;
    public const int Large = 40;
    public const int WatchedProduct = 50;
    public const int RepFlagged = 60;
    public const int NewLocation = 70;
}

/// <summary>An order being accepted, as an annotator sees it: the order and its lines as captured. The order is not yet saved
/// as Accepted, so an annotator that counts a Location's accepted orders doesn't count this one.</summary>
public sealed record OrderAnnotationContext(ReceivedOrder Order, TabletOrder Captured);

/// <summary>One note an annotator wants on the order: its kind, how consequential it is and the sentence head office reads.</summary>
public sealed record OrderNote(string Kind, int Rank, string Text);

/// <summary>Works out one kind of annotation for an order at acceptance (T-7.4.1, BR-NEW-001 "Annotate"). Each later flag (Large,
/// Watched Product, Oversold, Prospect, Rep-flagged) is another annotator registered beside this one; the acceptance job doesn't
/// change.</summary>
/// <remarks>An annotation only informs: it never stops, holds or changes an order. An annotator reads what it needs and returns
/// its notes, if any; it must not save anything.</remarks>
public interface IOrderAnnotator
{
    Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct);
}

/// <summary>Optional batch-prefetch capability for an <see cref="IOrderAnnotator"/> that reads shared state across a chunk of
/// orders being accepted together. Annotators that do not need batch prefetching only implement <see cref="IOrderAnnotator"/>.</summary>
public interface IBatchOrderAnnotator : IOrderAnnotator
{
    Task<IOrderAnnotationBatch> PrepareBatchAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct);
}

/// <summary>Prefetched annotation state for one chunk of orders from a single <see cref="IBatchOrderAnnotator"/>.</summary>
public interface IOrderAnnotationBatch
{
    Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct);

    /// <summary>Called after an order in the chunk is successfully committed as Accepted.</summary>
    void OnAccepted(OrderAnnotationContext order) { }
}

/// <summary>A note recorded on an order when it was accepted, as a plain sentence (H2.7). Recorded once and never recalculated:
/// an order is judged as captured. Only ever added; the database refuses to change or remove one.</summary>
public sealed class OrderAnnotation
{
    public const int MaximumKindLength = 40;
    public const int MaximumTextLength = 300;

    private OrderAnnotation() { }

    public Guid OrderId { get; private set; }
    /// <summary>Its place among the order's notes, most consequential first, from 1.</summary>
    public int Position { get; private set; }
    public string Kind { get; private set; } = "";
    public int Rank { get; private set; }
    public string Text { get; private set; } = "";
    public DateTimeOffset RecordedUtc { get; private set; }

    internal static OrderAnnotation Create(Guid orderId, int position, OrderNote note, DateTimeOffset recordedUtc) => new()
    {
        OrderId = orderId, Position = position, Kind = note.Kind, Rank = note.Rank, Text = note.Text,
        RecordedUtc = recordedUtc.ToUniversalTime()
    };
}

/// <summary>Runs every registered annotator for an order being accepted and turns their notes into annotations, most
/// consequential first. The caller adds them to the same save as the acceptance.</summary>
/// <remarks>An annotator that fails, or returns an unusable note, costs only its own notes: the error is logged and the order is
/// accepted without them (WI-073, "an annotation never stops an order").</remarks>
public sealed partial class OrderAnnotations(IEnumerable<IOrderAnnotator> annotators, ILogger<OrderAnnotations> logger)
{
    public async Task<IReadOnlyList<OrderAnnotation>> AnnotateAsync(OrderAnnotationContext order, DateTimeOffset recordedUtc,
        CancellationToken ct)
    {
        List<OrderNote> notes = [];
        foreach (IOrderAnnotator annotator in annotators)
            await CollectNotesAsync(annotator.GetType().Name, () => annotator.AnnotateAsync(order, ct), order.Order.Id, notes);
        return FinalizeNotes(order.Order.Id, recordedUtc, notes);
    }

    /// <summary>Prefetches batch state for any <see cref="IBatchOrderAnnotator"/> and returns a per-chunk annotation session.
    /// A failing batch prefetch logs an error and omits only that annotator's notes.</summary>
    public async Task<OrderAnnotationBatch> PrepareBatchAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct)
    {
        List<(string Name, IOrderAnnotationBatch Batch)> prepared = [];
        foreach (IOrderAnnotator annotator in annotators)
        {
            string name = annotator.GetType().Name;
            if (annotator is IBatchOrderAnnotator batchAnnotator)
            {
                try
                {
                    prepared.Add((name, await batchAnnotator.PrepareBatchAsync(orders, ct)));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    LogAnnotatorBatchFailed(logger, error, name);
                }
            }
            else
            {
                prepared.Add((name, new SingleOrderBatchAdapter(annotator)));
            }
        }
        return new OrderAnnotationBatch(this, prepared);
    }

    internal async Task<IReadOnlyList<OrderAnnotation>> AnnotateBatchOrderAsync(
        IReadOnlyList<(string Name, IOrderAnnotationBatch Batch)> prepared, OrderAnnotationContext order, DateTimeOffset recordedUtc,
        CancellationToken ct)
    {
        List<OrderNote> notes = [];
        foreach ((string name, IOrderAnnotationBatch batch) in prepared)
            await CollectNotesAsync(name, () => batch.AnnotateAsync(order, ct), order.Order.Id, notes);
        return FinalizeNotes(order.Order.Id, recordedUtc, notes);
    }

    internal void NotifyAccepted(IReadOnlyList<(string Name, IOrderAnnotationBatch Batch)> prepared, OrderAnnotationContext order)
    {
        foreach ((string name, IOrderAnnotationBatch batch) in prepared)
        {
            try
            {
                batch.OnAccepted(order);
            }
            catch (Exception error)
            {
                LogAnnotatorFailed(logger, error, name, order.Order.Id);
            }
        }
    }

    private async Task CollectNotesAsync(string annotatorName, Func<Task<IReadOnlyList<OrderNote>>> annotate, Guid orderId,
        List<OrderNote> notes)
    {
        try
        {
            foreach (OrderNote note in await annotate())
                if (IsUsable(note)) notes.Add(note);
                else LogUnusableOrderNote(logger, annotatorName, orderId);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogAnnotatorFailed(logger, error, annotatorName, orderId);
        }
    }

    private static IReadOnlyList<OrderAnnotation> FinalizeNotes(Guid orderId, DateTimeOffset recordedUtc, List<OrderNote> notes) =>
        // Stable: notes of the same rank keep the order their annotators gave them.
        [.. notes.OrderBy(note => note.Rank)
            .Select((note, index) => OrderAnnotation.Create(orderId, index + 1, note, recordedUtc))];

    private static bool IsUsable(OrderNote note) =>
        note.Kind is { Length: > 0 and <= OrderAnnotation.MaximumKindLength }
        && note.Text is { Length: > 0 and <= OrderAnnotation.MaximumTextLength } && !string.IsNullOrWhiteSpace(note.Text);

    private sealed class SingleOrderBatchAdapter(IOrderAnnotator annotator) : IOrderAnnotationBatch
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            annotator.AnnotateAsync(order, ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Annotator} gave order {OrderId} an unusable note, which was left out.")]
    private static partial void LogUnusableOrderNote(ILogger logger, string annotator, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Annotator} failed for order {OrderId}; the order is accepted without its notes.")]
    private static partial void LogAnnotatorFailed(ILogger logger, Exception error, string annotator, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Annotator} failed to prepare its batch; orders in this chunk are accepted without its notes.")]
    private static partial void LogAnnotatorBatchFailed(ILogger logger, Exception error, string annotator);
}

/// <summary>A prepared annotation session for one chunk of orders being accepted together.</summary>
public sealed class OrderAnnotationBatch
{
    private readonly OrderAnnotations owner;
    private readonly IReadOnlyList<(string Name, IOrderAnnotationBatch Batch)> prepared;

    internal OrderAnnotationBatch(OrderAnnotations owner, IReadOnlyList<(string Name, IOrderAnnotationBatch Batch)> prepared)
    {
        this.owner = owner;
        this.prepared = prepared;
    }

    public Task<IReadOnlyList<OrderAnnotation>> AnnotateAsync(OrderAnnotationContext order, DateTimeOffset recordedUtc,
        CancellationToken ct) =>
        owner.AnnotateBatchOrderAsync(prepared, order, recordedUtc, ct);

    public void OnAccepted(OrderAnnotationContext order) => owner.NotifyAccepted(prepared, order);
}
