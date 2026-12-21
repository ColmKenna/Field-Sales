using System.Globalization;
using System.Text.Json;
using FieldSales.Ordering.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>A told record this tablet made (T-8.5.1): waiting for Sync, held by the server (<see cref="SentUtc"/>), or refused by it
/// (<see cref="Refusal"/>). A refused record still stands on this tablet and is never sent again.</summary>
public sealed record StoredTold(TabletTold Record, DateTimeOffset SavedUtc, DateTimeOffset? SentUtc, string? Refusal);

public sealed partial class UnsentStore
{
    // Format 5 (T-8.5.1, WI-081 D4): told records live beside captured work, never in it, so they are not Unsent work. Rows keep the
    // order they were made (rowid): the newest naming a line decides it, and they upload in that order.
    private const string ToldTable = """
        CREATE TABLE told(id TEXT PRIMARY KEY, order_id TEXT NOT NULL, kind TEXT NOT NULL CHECK(kind IN ('Told','Undo')),
            saved_utc TEXT NOT NULL, json TEXT NOT NULL, sent_utc TEXT, refused_utc TEXT, refusal TEXT,
            CHECK(sent_utc IS NULL OR refused_utc IS NULL));
        """;

    // Format 7: index told records by order_id for screen reads and by pending status for Sync uploads.
    // Every row in told_pending has sent_utc IS NULL, so SQLite's implicit rowid suffix keeps the index in rowid order.
    private const string ToldIndexes = """
        CREATE INDEX told_order ON told(order_id);
        CREATE INDEX told_pending ON told(sent_utc) WHERE sent_utc IS NULL AND refused_utc IS NULL;
        """;

    /// <summary>Every told record on this tablet, in the order they were made. Asking never creates the database.</summary>
    public IReadOnlyList<StoredTold> ReadTold()
    {
        if (!File.Exists(workspace.UnsentPath)) return [];
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json, saved_utc, sent_utc, refusal FROM told ORDER BY rowid";
        return ReadToldRows(command);
    }

    /// <summary>Told records still waiting to upload, in the order they were made. Asking never creates the database.</summary>
    internal IReadOnlyList<StoredTold> ReadPendingTold()
    {
        if (!File.Exists(workspace.UnsentPath)) return [];
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json, saved_utc, sent_utc, refusal FROM told WHERE sent_utc IS NULL AND refused_utc IS NULL ORDER BY rowid";
        return ReadToldRows(command);
    }

    /// <summary>Every told record for these orders (waiting, sent, or refused), in the order they were made. Asking never creates the database.</summary>
    internal IReadOnlyList<StoredTold> ReadToldForOrders(IReadOnlyCollection<Guid> orderIds)
    {
        if (orderIds.Count == 0 || !File.Exists(workspace.UnsentPath)) return [];
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json, saved_utc, sent_utc, refusal FROM told WHERE order_id IN (SELECT value FROM json_each($ids)) ORDER BY rowid";
        // Guids need no escaping, and building the array here needs no reflection-based JSON in a trimmed build.
        command.Parameters.AddWithValue("$ids", $"[{string.Join(',', orderIds.Select(id => $"\"{id}\""))}]");
        return ReadToldRows(command);
    }

    private static List<StoredTold> ReadToldRows(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        List<StoredTold> rows = [];
        while (reader.Read())
            rows.Add(new(JsonSerializer.Deserialize(reader.GetString(0), ToldJsonContext.Default.TabletTold)!, Time(reader.GetString(1)),
                reader.IsDBNull(2) ? null : Time(reader.GetString(2)), reader.IsDBNull(3) ? null : reader.GetString(3)));
        return rows;
    }

    /// <summary>Saves the rep's told records together.</summary>
    internal void SaveTold(IReadOnlyList<TabletTold> records, DateTimeOffset savedUtc)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        foreach (TabletTold told in records) InsertTold(connection, transaction, told, savedUtc);
        transaction.Commit();
    }

    private static void InsertTold(SqliteConnection connection, SqliteTransaction transaction, TabletTold told, DateTimeOffset savedUtc)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO told(id, order_id, kind, saved_utc, json) VALUES($id, $order, $kind, $saved, $json)";
        command.Parameters.AddWithValue("$id", told.Id.ToString());
        command.Parameters.AddWithValue("$order", told.OrderId.ToString());
        command.Parameters.AddWithValue("$kind", told.Kind.ToString());
        command.Parameters.AddWithValue("$saved", Stamp(savedUtc));
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(told, ToldJsonContext.Default.TabletTold));
        command.ExecuteNonQuery();
    }

    /// <summary>Takes back a told record (S13): one the server doesn't hold (waiting, or refused) is deleted, so nothing is sent; one it
    /// holds is answered by <paramref name="undo"/>, which names it. False when this tablet has no such told record.</summary>
    internal bool UndoTold(Guid toldId, TabletTold undo, DateTimeOffset savedUtc)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sent_utc IS NOT NULL FROM told WHERE id=$id AND kind='Told'";
        command.Parameters.AddWithValue("$id", toldId.ToString());
        if (command.ExecuteScalar() is not long held) return false;
        if (held == 0)
        {
            command.CommandText = "DELETE FROM told WHERE id=$id";
            command.ExecuteNonQuery();
        }
        else InsertTold(connection, transaction, undo, savedUtc);
        transaction.Commit();
        return true;
    }

    /// <summary>Records that the server holds this told record. If the rep took it back while it was on its way, its row is gone, so
    /// <paramref name="undo"/> is saved instead to take it back at the next Sync.</summary>
    internal void MarkToldSent(Guid toldId, DateTimeOffset sentUtc, TabletTold undo)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE told SET sent_utc=$sent WHERE id=$id AND sent_utc IS NULL AND refused_utc IS NULL";
        command.Parameters.AddWithValue("$id", toldId.ToString());
        command.Parameters.AddWithValue("$sent", Stamp(sentUtc));
        if (command.ExecuteNonQuery() == 0)
        {
            command.CommandText = "SELECT 1 FROM told WHERE id=$id";
            if (command.ExecuteScalar() is null) InsertTold(connection, transaction, undo, sentUtc);
        }
        transaction.Commit();
    }

    /// <summary>Keeps the server's refusal of a told record (a technical fault) for support. The record still stands on this tablet.</summary>
    internal void MarkToldRefused(Guid toldId, string refusal, DateTimeOffset refusedUtc)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE told SET refused_utc=$at, refusal=$refusal WHERE id=$id AND sent_utc IS NULL";
        command.Parameters.AddWithValue("$id", toldId.ToString());
        command.Parameters.AddWithValue("$at", Stamp(refusedUtc));
        command.Parameters.AddWithValue("$refusal", refusal);
        command.ExecuteNonQuery();
    }

    /// <summary>Which of these orders this tablet sent, so their sent order (T-08) can be opened here.</summary>
    internal HashSet<Guid> SentOrderIds(IReadOnlyCollection<Guid> orderIds)
    {
        if (orderIds.Count == 0 || !File.Exists(workspace.UnsentPath)) return [];
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM sent WHERE kind='Order' AND id IN (SELECT value FROM json_each($ids))";
        // Guids need no escaping, and building the array here needs no reflection-based JSON in a trimmed build.
        command.Parameters.AddWithValue("$ids", $"[{string.Join(',', orderIds.Select(id => $"\"{id}\""))}]");
        using SqliteDataReader reader = command.ExecuteReader();
        HashSet<Guid> sent = [];
        while (reader.Read()) sent.Add(Guid.Parse(reader.GetString(0)));
        return sent;
    }

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string stored) => DateTimeOffset.Parse(stored, CultureInfo.InvariantCulture);
}
