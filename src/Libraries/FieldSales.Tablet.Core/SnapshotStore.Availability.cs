using System.Text.Json;
using System.Text.Json.Serialization;
using FieldSales.Catalogue.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

// Store only exceptions to Active on the staged generation, alongside contact replacements.
// The existing activation and retirement transactions also switch these facts.
internal sealed record StoredAvailability(ProductAvailabilityState State, DateOnly? ExpectedBack)
{
    internal static readonly StoredAvailability Active = new(ProductAvailabilityState.Active, null);
    internal Orderability Orderability { get; } = ProductOrderability.Of(new(State, ExpectedBack));
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Dictionary<Guid, StoredAvailability>), TypeInfoPropertyName = "ByProduct")]
internal sealed partial class AvailabilityMetadataJson : JsonSerializerContext;

public sealed partial class SnapshotStore
{
    internal static void CollectAvailability(SnapshotProduct product, int minor, Dictionary<Guid, StoredAvailability> availability)
    {
        if (product.AvailabilityState == ProductAvailabilityState.Active && product.ExpectedBack is null) return;
        if (minor < 8 || product.AvailabilityState is not (ProductAvailabilityState.Unavailable or ProductAvailabilityState.TemporarilyUnavailable)
            || (product.ExpectedBack != null && product.AvailabilityState != ProductAvailabilityState.TemporarilyUnavailable))
            throw new InvalidDataException("Invalid product availability for this snapshot version.");
        availability[product.Id] = new(product.AvailabilityState, product.ExpectedBack);
    }

    internal static void WriteAvailability(SqliteConnection connection, string generation, Dictionary<Guid, StoredAvailability> availability)
    {
        if (availability.Count == 0) return;
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            UPDATE generations SET manifest=json_set(manifest, '$.productAvailability', json($facts))
            WHERE id=$g AND state='staged'
            """;
        command.Parameters.AddWithValue("$facts", JsonSerializer.Serialize(availability, AvailabilityMetadataJson.Default.ByProduct));
        command.Parameters.AddWithValue("$g", generation);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("The staged snapshot is no longer available for product availability.");
    }

    private static Dictionary<Guid, StoredAvailability> ReadAvailability(SqliteCommand command)
    {
        command.CommandText = """
            SELECT json_extract(g.manifest, '$.productAvailability')
            FROM generations g JOIN active a ON a.generation=g.id
            """;
        return command.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize(json, AvailabilityMetadataJson.Default.ByProduct)!
            : [];
    }

    private static SnapshotProduct WithAvailability(SqliteCommand command, SnapshotProduct product)
    {
        command.CommandText = """
            SELECT json_extract(g.manifest, '$.productAvailability."' || $id || '"')
            FROM generations g JOIN active a ON a.generation=g.id
            """;
        if (command.ExecuteScalar() is not string json) return product;
        var facts = JsonSerializer.Deserialize(json, AvailabilityMetadataJson.Default.StoredAvailability)!;
        return product with { AvailabilityState = facts.State, ExpectedBack = facts.ExpectedBack };
    }
}
