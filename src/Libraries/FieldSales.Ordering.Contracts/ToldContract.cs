using System.Text.Json;
using System.Text.Json.Serialization;

namespace FieldSales.Ordering.Contracts;

/// <summary>The rep's record that they told a shop about lines removed from its order, or took that back (T-8.5.1, WI-081 D3–D5).
/// The tablet stores it as it was made and uploads it at Sync; the server applies it once, so a re-send changes nothing.</summary>
public static class ToldContract
{
    public const string Schema = "field-sales-told";
    public const int CurrentVersion = 1;

    public static JsonSerializerOptions JsonOptions => ToldJsonContext.Default.Options;
}

[JsonConverter(typeof(JsonStringEnumConverter<ToldKind>))]
public enum ToldKind
{
    /// <summary>The rep told the shop about the named lines.</summary>
    Told,
    /// <summary>The rep took back the told record named by <see cref="TabletTold.Undoes"/>.</summary>
    Undo
}

/// <summary>One told record. <see cref="LineIds"/> are the removed lines the tablet knew of on the order when it was made, so a
/// line removed later is not covered (EC-NEW-007).</summary>
/// <param name="RecordedUtc">When the rep told the shop (the tap, or the save of the Call that told them), or when they took it
/// back.</param>
/// <param name="CallId">The Call whose saving recorded this told record; null when the rep tapped Told them (WI-081 D8).</param>
/// <param name="Undoes">For an <see cref="ToldKind.Undo"/>, the told record it takes back.</param>
public sealed record TabletTold(string Schema, int Version, Guid Id, ToldKind Kind, string CapturingRep, Guid OrderId,
    Guid LocationId, IReadOnlyList<Guid> LineIds, DateTimeOffset RecordedUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? CallId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Undoes = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TabletTold))]
public sealed partial class ToldJsonContext : JsonSerializerContext;
