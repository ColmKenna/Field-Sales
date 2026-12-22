using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>The active snapshot; <see cref="CompletedUtc"/> is the rep's "Last synced" time.</summary>
public sealed record ActiveSnapshot(string Generation, DateTimeOffset CompletedUtc, SnapshotManifest Manifest);

/// <summary>The active snapshot metadata and its active location count without loading every location row.</summary>
public sealed record ActiveSnapshotSummary(ActiveSnapshot? Active, int LocationCount);

public sealed record HomeLocation(Guid Id, string Name, string TownName, string CustomerName);

/// <summary>The hashes the server sent with a download, checked before the snapshot can become active.</summary>
public sealed record ExpectedSnapshot(string GzipSha256, string PlainSha256);

/// <summary>Test-only pause points at the recovery boundaries, as in the spike.</summary>
public sealed class SnapshotHooks
{
    public Action<string>? AtBoundary { get; init; }
}

/// <summary>The rep's Morning Snapshots in SQLite generations (1C, from the spike's verified model).</summary>
/// <remarks>
/// A download is imported as a staged generation and verified (both hashes, rep, version, counts) before one
/// transaction makes it active. The previous active generation is kept; older ones are retired in that same
/// transaction and deleted afterwards in bounded batches (D2-B), so Sync ends at the switch. Opening the store
/// retires any staged generation an interrupted import left behind; <see cref="PurgeRetiredAsync"/> then
/// finishes any deletion still owed, including after the app stopped part-way.
/// </remarks>
public sealed partial class SnapshotStore
{
    /// <summary>Rows per staged import transaction. The staged rows are written with synchronous NORMAL: nothing reads a staged
    /// generation, a crash can lose only its rows, and the next open retires it. Activation runs with FULL.</summary>
    internal const int BatchRows = 2000;
    internal const int PurgeBatchRows = 2000;
    internal const long MaximumPlainBytes = 1L << 30;
    internal static readonly int[] ReadableMajors = [SnapshotContract.CurrentMajor];
    /// <summary>The longest rejection reason head office can give (the server's limit), so a longer one is a damaged snapshot.</summary>
    internal const int MaximumRejectionReasonLength = 200;

    private static readonly string GenerationRowCountSql =
        $"SELECT g.id, g.state, {string.Join(" + ", SnapshotSchema.ChildTables.Select(table => $"(SELECT COUNT(*) FROM {table} WHERE generation=g.id)"))} FROM generations g ORDER BY g.completed, g.id";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);
    private readonly RepWorkspace workspace;
    private readonly TimeProvider clock;
    private readonly SnapshotImporter importer;
    private readonly SnapshotPurger purger;

    public SnapshotStore(RepWorkspace workspace, TimeProvider? clock = null)
    {
        this.workspace = workspace;
        this.clock = clock ?? TimeProvider.System;
        importer = new(this.workspace, this.clock);
        purger = new(this.workspace.SnapshotPath, GateFor(this.workspace));
        using SqliteConnection connection = SnapshotSchema.Open(workspace.SnapshotPath);
        Engine = SqliteEngine.Preflight(connection);
        SqliteEngine.Execute(connection, "UPDATE generations SET state='retired' WHERE state='staged'");
    }

    public SqliteEngine Engine { get; }
    internal static SemaphoreSlim GateFor(RepWorkspace workspace) => Gates.GetOrAdd(workspace.SnapshotPath, _ => new(1, 1));
    private SemaphoreSlim Gate => GateFor(workspace);

    /// <summary>Opens a read connection without re-running schema checks already verified on construction.</summary>
    internal SqliteConnection OpenRead() => SqliteEngine.Open(workspace.SnapshotPath);

    public ActiveSnapshot? ReadActive()
    {
        using SqliteConnection connection = OpenRead();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT g.id, g.completed, g.manifest FROM active a JOIN generations g ON g.id=a.generation WHERE g.state='complete'";
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read()
            ? new(reader.GetString(0), DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                JsonSerializer.Deserialize<SnapshotManifest>(reader.GetString(2), SnapshotContract.JsonOptions)!)
            : null;
    }

    /// <summary>Reads the active snapshot metadata and its location count using <c>COUNT(*)</c> in one deferred transaction.</summary>
    public ActiveSnapshotSummary ReadActiveSummary()
    {
        using SqliteConnection connection = OpenRead();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT g.id, g.completed, g.manifest FROM active a JOIN generations g ON g.id=a.generation WHERE g.state='complete'";
        ActiveSnapshot? active;
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            active = reader.Read()
                ? new(reader.GetString(0), DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                    JsonSerializer.Deserialize<SnapshotManifest>(reader.GetString(2), SnapshotContract.JsonOptions)!)
                : null;
        }
        int locationCount = 0;
        if (active is not null)
        {
            command.CommandText = "SELECT COUNT(*) FROM locations WHERE generation=$g";
            command.Parameters.AddWithValue("$g", active.Generation);
            locationCount = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        transaction.Commit();
        return new(active, locationCount);
    }

    /// <summary>The active snapshot and its Location count, read on a worker thread while holding the store's gate, so a screen's
    /// thread never waits on SQLite and both come from one snapshot even while a Sync is applying the next.</summary>
    public async Task<ActiveSnapshotSummary> ReadActiveSummaryAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try { return await Task.Run(ReadActiveSummary, ct); }
        finally { Gate.Release(); }
    }

    /// <summary>The active snapshot's Locations for Home, by name.</summary>
    public IReadOnlyList<HomeLocation> ReadLocations()
    {
        using SqliteConnection connection = OpenRead();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.id, l.name, l.town_name, l.customer_name FROM locations l JOIN active a ON a.generation=l.generation
            ORDER BY l.name COLLATE NOCASE, l.id
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        List<HomeLocation> locations = [];
        while (reader.Read())
            locations.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        return locations;
    }

    /// <summary>The active snapshot and its Locations, read on a worker thread while holding the store's gate, so a screen's
    /// thread never waits on SQLite and both come from one snapshot even while a Sync is applying the next.</summary>
    public async Task<(ActiveSnapshot? Active, IReadOnlyList<HomeLocation> Locations)> ReadActiveLocationsAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try { return await Task.Run(() => (ReadActive(), ReadLocations()), ct); }
        finally { Gate.Release(); }
    }

    /// <summary>Counts rows per generation and state, for verification and diagnostics.</summary>
    internal IReadOnlyList<(string Generation, string State, long Rows)> Generations()
    {
        using SqliteConnection connection = OpenRead();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = GenerationRowCountSql;
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string, string, long)> rows = [];
        while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
        return rows;
    }

    /// <summary>Imports a downloaded snapshot and makes it active only once it is whole and verified.</summary>
    /// <remarks>Storage work runs on a worker thread: the SQLite provider's I/O is synchronous.</remarks>
    public async Task<ActiveSnapshot> ApplyAsync(string gzipPath, ExpectedSnapshot expected, SnapshotHooks? hooks = null,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try { return await Task.Run(() => importer.Apply(gzipPath, expected, hooks ?? new(), ct), ct); }
        finally { Gate.Release(); }
    }

    /// <summary>Deletes retired generations in bounded batches, so no single step holds the database for long.</summary>
    public Task PurgeRetiredAsync(SnapshotHooks? hooks = null, CancellationToken ct = default) =>
        purger.PurgeRetiredAsync(hooks ?? new(), ct);
}
