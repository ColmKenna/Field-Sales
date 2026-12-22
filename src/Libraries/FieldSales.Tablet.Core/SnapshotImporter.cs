using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>Streams, verifies, stages, and atomically activates downloaded snapshots.</summary>
internal sealed class SnapshotImporter(RepWorkspace workspace, TimeProvider clock)
{
    internal ActiveSnapshot Apply(string gzipPath, ExpectedSnapshot expected, SnapshotHooks hooks, CancellationToken ct)
    {
        using SqliteConnection connection = SnapshotSchema.Open(workspace.SnapshotPath);
        string generation = Guid.NewGuid().ToString("N");
        SnapshotManifest? manifest = null;
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements = [];
        Dictionary<Guid, StoredAvailability> availability = [];
        Dictionary<string, int> counts = SnapshotFamilies.CreateZeroCounts();
        try
        {
            StageDownload(connection, generation, gzipPath, expected, hooks, counts, contactReplacements, availability, s => manifest = s, ct);
            if (!SnapshotFamilies.CountsMatch(manifest!.Counts, counts))
                throw new InvalidDataException("The downloaded snapshot is incomplete: its counts do not match.");
            SnapshotReferenceVerifier.Verify(connection, generation);
            SnapshotStore.WriteContactReplacements(connection, generation, manifest, contactReplacements);
            SnapshotStore.WriteAvailability(connection, generation, availability);
            LocationRetention.BeforeActivation(workspace, connection);
            hooks.AtBoundary?.Invoke("before-activation");
            ct.ThrowIfCancellationRequested();
            DateTimeOffset completed = clock.GetUtcNow();
            Activate(connection, generation, completed);
            hooks.AtBoundary?.Invoke("after-activation");
            return new(generation, completed, manifest);
        }
        catch when (manifest is not null)
        {
            TryRetireStaged(connection, generation);
            throw;
        }
    }

    private void StageDownload(SqliteConnection connection, string generation, string gzipPath, ExpectedSnapshot expected,
        SnapshotHooks hooks, Dictionary<string, int> counts, Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements,
        Dictionary<Guid, StoredAvailability> availability, Action<SnapshotManifest> onStaged, CancellationToken ct)
    {
        // The download is hashed as it is decompressed, in the one pass over the file.
        using SnapshotImportCommands commands = new(connection, generation);
        using FileStream file = File.OpenRead(gzipPath);
        using HashingReadStream compressed = new(file, long.MaxValue);
        using GZipStream gzip = new(compressed, CompressionMode.Decompress);
        using HashingReadStream plain = new(gzip, SnapshotStore.MaximumPlainBytes);
        SqliteTransaction? batch = null;
        int rows = 0, minor = 0;
        SqliteEngine.Execute(connection, "PRAGMA synchronous=NORMAL");
        try
        {
            try
            {
                new SnapshotDocumentReader(plain).Read(
                    received => minor = StageManifest(connection, generation, received, onStaged),
                    (family, entity) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        batch ??= connection.BeginTransaction();
                        SnapshotRowInserter.Insert(commands, batch, minor, family, entity, contactReplacements, availability);
                        counts[family]++;
                        if (++rows % SnapshotStore.BatchRows == 0) CommitBatch(ref batch, rows, hooks);
                    }, ct);
            }
            catch (Exception failure) when (failure is JsonException or InvalidDataException)
            {
                batch?.Dispose(); batch = null;
                if (!DownloadMatches(compressed, expected.GzipSha256)) throw DownloadHashMismatch(failure);
                if (failure is JsonException) throw new InvalidDataException("The downloaded snapshot is malformed.", failure);
                throw;
            }
            if (batch is not null) CommitBatch(ref batch, rows: 0, hooks);
            SqliteEngine.Execute(connection, "PRAGMA synchronous=FULL");
            if (!DownloadMatches(compressed, expected.GzipSha256)) throw DownloadHashMismatch(null);
            if (plain.FinishHash() != expected.PlainSha256)
                throw new InvalidDataException("The downloaded snapshot does not match its content hash.");
        }
        finally { batch?.Dispose(); }
    }

    private int StageManifest(SqliteConnection connection, string generation, SnapshotManifest received, Action<SnapshotManifest> onStaged)
    {
        int minor = Validate(received);
        onStaged(received);
        using SqliteCommand create = connection.CreateCommand();
        create.CommandText = "INSERT INTO generations(id, state, manifest) VALUES($id, 'staged', $manifest)";
        create.Parameters.AddWithValue("$id", generation);
        create.Parameters.AddWithValue("$manifest", JsonSerializer.Serialize(received, SnapshotJsonContext.Default.SnapshotManifest));
        create.ExecuteNonQuery();
        return minor;
    }

    private static void CommitBatch(ref SqliteTransaction? batch, int rows, SnapshotHooks hooks)
    {
        batch!.Commit(); batch.Dispose(); batch = null;
        if (rows == SnapshotStore.BatchRows) hooks.AtBoundary?.Invoke("import");
    }

    private static bool DownloadMatches(HashingReadStream compressed, string expectedSha256)
    { compressed.CopyTo(Stream.Null); return compressed.FinishHash() == expectedSha256; }

    private static InvalidDataException DownloadHashMismatch(Exception? failure) => new("The downloaded snapshot does not match its hash.", failure);

    private int Validate(SnapshotManifest manifest)
    {
        string[] version = (manifest.Version ?? "").Split('.');
        if (manifest.Schema != SnapshotContract.Schema || version.Length != 2
            || !int.TryParse(version[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(version[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
            || !SnapshotStore.ReadableMajors.Contains(major))
            throw new InvalidDataException("This app cannot read the downloaded snapshot version.");
        if (manifest.RepSubject != workspace.RepSubject) throw new InvalidDataException("The downloaded snapshot belongs to another rep.");
        if (!SnapshotFamilies.HasValidCounts(manifest.Counts, minor)) throw new InvalidDataException("The snapshot manifest is invalid.");
        return minor;
    }

    private static void Activate(SqliteConnection connection, string generation, DateTimeOffset completed)
    {
        using SqliteTransaction activation = connection.BeginTransaction();
        using SqliteCommand activate = connection.CreateCommand();
        activate.Transaction = activation;
        activate.CommandText = """
            UPDATE generations SET state='retired' WHERE state='complete' AND id NOT IN (SELECT generation FROM active);
            UPDATE generations SET state='complete', completed=$when WHERE id=$g;
            INSERT INTO active(singleton, generation) VALUES(1, $g) ON CONFLICT(singleton) DO UPDATE SET generation=excluded.generation;
            """;
        activate.Parameters.AddWithValue("$g", generation);
        activate.Parameters.AddWithValue("$when", completed.ToString("O", CultureInfo.InvariantCulture));
        activate.ExecuteNonQuery();
        activation.Commit();
    }

    private static void TryRetireStaged(SqliteConnection connection, string generation)
    {
        try
        {
            using SqliteCommand retire = connection.CreateCommand();
            retire.CommandText = "UPDATE generations SET state='retired' WHERE id=$g AND state='staged'";
            retire.Parameters.AddWithValue("$g", generation);
            retire.ExecuteNonQuery();
        }
        catch (SqliteException) { }
    }
}
