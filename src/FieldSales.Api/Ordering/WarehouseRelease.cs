using System.Text.Json;
using System.Text.Json.Serialization;

namespace FieldSales.Api.Ordering;

/// <summary>One whole order handed to the warehouse (T-7.1.1): what to send and where. The release id is the warehouse's
/// de-duplication key, so the same id and body may be sent again safely.</summary>
/// <remarks>Provisional: the field names are ours until the warehouse confirms its contract (MI-04). An order is never
/// split, so each line carries its full accepted quantity in the unit it was ordered in.</remarks>
public sealed record WarehouseRelease(Guid ReleaseId, Guid OrderId, Guid DeliveryLocationId, Guid OrderedById, DateOnly TakenOn,
    IReadOnlyList<WarehouseReleaseLine> Lines);

public sealed record WarehouseReleaseLine(Guid LineId, Guid ProductId, string ProductCode, decimal Quantity, string Unit);

/// <summary>The warehouse's acknowledgement: it must name the release it confirms and give its own reference for it.</summary>
public sealed record WarehouseReleaseConfirmation(Guid ReleaseId, string WarehouseReference);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WarehouseRelease))]
[JsonSerializable(typeof(WarehouseReleaseConfirmation))]
public sealed partial class WarehouseJsonContext : JsonSerializerContext;
