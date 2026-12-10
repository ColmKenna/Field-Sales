using System.Text.Json;
using System.Text.Json.Serialization;

namespace FieldSales.Ordering.Contracts;

/// <summary>The order record the tablet captures and the server accepts unchanged (T-5.1.1, hand-off to T-4.1.2).</summary>
/// <remarks>
/// One type serves both sides, so an uploaded order needs no mapping. The tablet stores the serialized body as an
/// Unsent Order. <c>locationId</c> stays a top-level property because the tablet reads it from any Unsent item to
/// keep that shop's details. A captured price or quantity never changes after capture; later pricing (E6) adds
/// price candidates without changing this shape. Add fields only as optional, additive properties.
/// </remarks>
public static class OrderContract
{
    public const string Schema = "field-sales-order";
    public const int CurrentVersion = 1;

    /// <summary>The kind and label of the only price source until the full price engine arrives.</summary>
    public const string BasePriceKind = "Base";
    public const string BasePriceLabel = "Base price";

    /// <summary>Web defaults with source-generated metadata, so trimmed tablet Release builds keep (de)serialization.</summary>
    public static JsonSerializerOptions JsonOptions => OrderJsonContext.Default.Options;
}

/// <summary>The tablet states an order can hold before upload. Sent and Needs Attention arrive with Sync.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OrderState>))]
public enum OrderState { InProgress, ReadyToSend }

/// <summary>The snapshot a value was captured against: its contract version and the moment it was built.</summary>
public sealed record OrderSnapshotRef(string Version, DateTimeOffset BuiltUtc);

/// <summary>One price considered for a line. Only the base price is a candidate until E6.</summary>
public sealed record OrderPriceCandidate(string Kind, string Label, decimal Amount, bool IsWinner);

/// <summary>The price a line captured, with where it came from and every candidate considered.</summary>
public sealed record OrderLinePrice(decimal Amount, string Kind, string Label, IReadOnlyList<OrderPriceCandidate> Candidates);

/// <summary>A product on an order. The product code and name are kept as captured, so the line still reads
/// correctly if the product is later renamed or hidden. Quantity is in <see cref="Unit"/>.</summary>
public sealed record OrderLine(Guid Id, Guid ProductId, string ProductCode, string ProductName, decimal Quantity,
    string Unit, OrderLinePrice Price, OrderSnapshotRef Snapshot);

/// <summary>An order taken for one Location. For an ordinary order the Location it counts at
/// (<see cref="OrderedById"/>) is the Location it is for (<see cref="LocationId"/>).</summary>
/// <param name="Flag">The rep's request that head office look at the order (WI-074), or null. Optional and additive: an
/// unflagged order serializes exactly as before, and an order from before the flag reads as unflagged.</param>
public sealed record TabletOrder(string Schema, int Version, Guid Id, OrderState State, Guid LocationId,
    Guid OrderedById, string CapturingRep, DateOnly TakenOn, Guid? CallId, OrderSnapshotRef Snapshot,
    IReadOnlyList<OrderLine> Lines,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OrderRepFlag? Flag = null);

/// <summary>A rep's "please look at this" on an order, with an optional note for head office (T-7.4.2, WI-074 D4, D7). It
/// only informs: head office reads it as an annotation, and it never changes how the order is accepted.</summary>
public sealed record OrderRepFlag(string? Note)
{
    public const int MaximumNoteLength = 200;
    public const string NoteTooLong = "Keep the note to 200 characters or fewer.";
    public const string NoteHasControlCharacters = "The note can't contain tabs or line breaks.";

    /// <summary>The flag for what the rep typed: the note trimmed, and none when nothing is left.</summary>
    public static OrderRepFlag For(string? note) => new(string.IsNullOrWhiteSpace(note) ? null : note.Trim());

    /// <summary>Why <paramref name="note"/> can't be saved as typed (after trimming), or null when it can.</summary>
    public static string? Problem(string? note) => note?.Trim() switch
    {
        null or "" => null,
        { Length: > MaximumNoteLength } => NoteTooLong,
        { } text when text.Any(char.IsControl) => NoteHasControlCharacters,
        _ => null
    };

    /// <summary>True when the note is absent or already trimmed and within the rules, as the tablet saves it.</summary>
    [JsonIgnore]
    public bool IsWellFormed => Note is null || (Note.Length > 0 && Note == Note.Trim() && Problem(Note) is null);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TabletOrder))]
[JsonSerializable(typeof(OrderLine))]
[JsonSerializable(typeof(OrderLinePrice))]
[JsonSerializable(typeof(OrderPriceCandidate))]
[JsonSerializable(typeof(OrderSnapshotRef))]
[JsonSerializable(typeof(OrderRepFlag))]
public sealed partial class OrderJsonContext : JsonSerializerContext;
