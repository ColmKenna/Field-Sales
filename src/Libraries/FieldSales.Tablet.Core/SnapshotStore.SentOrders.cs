using System.Globalization;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>What the last Sync said of one of the rep's sent orders (T-7.5.1, snapshot 1.7): its status, head office's reason
/// when it was rejected, what was despatched of each line per day, and when that was read on the server.</summary>
public sealed record SentOrderStatus(Guid OrderId, string Status, string? RejectionReason, IReadOnlyList<SnapshotOrderDespatch> Despatches,
    DateTimeOffset SyncedUtc);

public sealed partial class SnapshotStore
{
    /// <summary>The last known status of each of the rep's sent orders at <paramref name="locationId"/>, by order, from one active
    /// generation. Empty with no snapshot, or one from before 1.7.</summary>
    public IReadOnlyDictionary<Guid, SentOrderStatus> ReadSentOrderStatuses(Guid locationId) => ReadSentOrders(locationId, null);

    /// <summary>The last known status of one sent order, or null when the last Sync didn't carry it (sent since, or too old).</summary>
    public SentOrderStatus? ReadSentOrderStatus(Guid orderId) => ReadSentOrders(null, orderId).GetValueOrDefault(orderId);

    private Dictionary<Guid, SentOrderStatus> ReadSentOrders(Guid? locationId, Guid? orderId)
    {
        Dictionary<Guid, SentOrderStatus> statuses = [];
        if (!File.Exists(workspace.SnapshotPath)) return statuses;
        using SqliteConnection connection = OpenRead();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT g.id, g.manifest FROM active a JOIN generations g ON g.id=a.generation WHERE g.state='complete'";
        string generation;
        DateTimeOffset synced;
        using (SqliteDataReader active = command.ExecuteReader())
        {
            if (!active.Read()) return statuses;
            generation = active.GetString(0);
            synced = System.Text.Json.JsonSerializer.Deserialize<SnapshotManifest>(active.GetString(1), SnapshotContract.JsonOptions)!.BuiltUtc;
        }
        command.Parameters.AddWithValue("$g", generation);
        command.Parameters.AddWithValue("$location", (object?)locationId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$order", (object?)orderId?.ToString() ?? DBNull.Value);
        const string Which = "o.generation=$g AND ($location IS NULL OR o.location_id=$location) AND ($order IS NULL OR o.order_id=$order)";
        command.CommandText = $"SELECT o.order_id, o.status, o.rejection_reason FROM sent_orders o WHERE {Which}";
        List<(Guid Id, string Status, string? Reason)> orders = [];
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read()) orders.Add((Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        command.CommandText = $"""
            SELECT d.order_id, d.line_id, d.despatched_on, d.quantity FROM order_despatches d
            JOIN sent_orders o ON o.generation=d.generation AND o.order_id=d.order_id
            WHERE {Which} ORDER BY d.order_id, d.despatched_on, d.line_id
            """;
        ILookup<Guid, SnapshotOrderDespatch> despatches;
        List<SnapshotOrderDespatch> rows = [];
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read())
                rows.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)),
                    DateOnly.ParseExact(reader.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture)));
        despatches = rows.ToLookup(row => row.OrderId);
        transaction.Commit();
        foreach ((Guid id, string status, string? reason) in orders)
            statuses[id] = new(id, status, reason, [.. despatches[id]], synced);
        return statuses;
    }
}
