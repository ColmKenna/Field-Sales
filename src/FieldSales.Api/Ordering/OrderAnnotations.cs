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
        {
            try
            {
                foreach (OrderNote note in await annotator.AnnotateAsync(order, ct))
                    if (IsUsable(note)) notes.Add(note);
                    else LogUnusableOrderNote(logger, annotator.GetType().Name, order.Order.Id);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                LogAnnotatorFailed(logger, error, annotator.GetType().Name, order.Order.Id);
            }
        }
        // Stable: notes of the same rank keep the order their annotators gave them.
        return [.. notes.OrderBy(note => note.Rank)
            .Select((note, index) => OrderAnnotation.Create(order.Order.Id, index + 1, note, recordedUtc))];
    }

    private static bool IsUsable(OrderNote note) =>
        note.Kind is { Length: > 0 and <= OrderAnnotation.MaximumKindLength }
        && note.Text is { Length: > 0 and <= OrderAnnotation.MaximumTextLength } && !string.IsNullOrWhiteSpace(note.Text);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Annotator} gave order {OrderId} an unusable note, which was left out.")]
    private static partial void LogUnusableOrderNote(ILogger logger, string annotator, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Annotator} failed for order {OrderId}; the order is accepted without its notes.")]
    private static partial void LogAnnotatorFailed(ILogger logger, Exception error, string annotator, Guid orderId);
}
