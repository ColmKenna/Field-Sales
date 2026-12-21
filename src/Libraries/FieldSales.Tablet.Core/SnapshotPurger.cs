using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>Deletes retired snapshot generations in bounded batches and checkpoints the WAL.</summary>
internal sealed class SnapshotPurger(string snapshotPath, SemaphoreSlim gate)
{
    internal async Task PurgeRetiredAsync(SnapshotHooks hooks, CancellationToken ct)
    {
        bool reported = false;
        while (true)
        {
            await gate.WaitAsync(ct);
            bool more;
            try { more = await Task.Run(PurgeBatch, ct); }
            finally { gate.Release(); }
            if (!more) break;
            if (!reported) { reported = true; hooks.AtBoundary?.Invoke("purge-batch"); }
        }
        using SqliteConnection connection = SnapshotSchema.Open(snapshotPath);
        SqliteEngine.Execute(connection, "PRAGMA wal_checkpoint(PASSIVE)");
    }

    // One batch from one retired generation; the generation row goes once its rows are gone.
    private bool PurgeBatch()
    {
        using SqliteConnection connection = SnapshotSchema.Open(snapshotPath);
        using SqliteCommand next = connection.CreateCommand();
        next.CommandText = "SELECT id FROM generations WHERE state='retired' ORDER BY id LIMIT 1";
        if (next.ExecuteScalar() is not string generation) return false;
        using SqliteTransaction transaction = connection.BeginTransaction();
        foreach (string table in SnapshotSchema.ChildTables)
        {
            using SqliteCommand delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = $"DELETE FROM {table} WHERE rowid IN (SELECT rowid FROM {table} WHERE generation=$g LIMIT {SnapshotStore.PurgeBatchRows})";
            delete.Parameters.AddWithValue("$g", generation);
            if (delete.ExecuteNonQuery() > 0) { transaction.Commit(); return true; }
        }
        using SqliteCommand remove = connection.CreateCommand();
        remove.Transaction = transaction;
        remove.CommandText = "DELETE FROM generations WHERE id=$g AND state='retired'";
        remove.Parameters.AddWithValue("$g", generation);
        remove.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }
}
