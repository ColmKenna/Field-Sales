namespace FieldSales.Api.Ordering;

/// <summary>Annotates an order the rep asked head office to look at: "Rep-flagged", or "Rep-flagged — {note}" (T-7.4.2,
/// HO-US-002 S1, WI-074 D5). It reads the flag as captured and only informs, like every annotation.</summary>
public sealed class RepFlaggedAnnotator : IOrderAnnotator
{
    public const string Kind = "RepFlagged";
    public const string Label = "Rep-flagged";

    public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<OrderNote>>(order.Captured.Flag is { } flag
            ? [new OrderNote(Kind, OrderAnnotationRank.RepFlagged, flag.Note is null ? Label : $"{Label} — {flag.Note}")]
            : []);
}
