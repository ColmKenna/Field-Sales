using System.Text.Json;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

public sealed record OfflineLocationDetail(SnapshotLocation Location, bool IsAssigned, bool HasUnsentOrder);

public sealed partial class SnapshotStore
{
    /// <summary>The current assignment wins. A retained identity is visible only while this rep
    /// has Unsent work referencing it, and never grants permission to start new work.</summary>
    public OfflineLocationDetail? ReadLocation(Guid id)
    {
        Gate.Wait();
        try { return ReadLocationHeld(id); }
        finally { Gate.Release(); }
    }

    /// <summary><see cref="ReadLocation"/> for a caller that already holds the store's gate.</summary>
    internal OfflineLocationDetail? ReadLocationHeld(Guid id)
    {
        using SqliteConnection connection = OpenRead();
        SnapshotLocation? assigned = ReadAssignedLocation(connection, id);
        if (assigned is not null) return new(assigned, true, false);
        Dictionary<Guid, bool> references = LocationRetention.References(workspace);
        if (!references.TryGetValue(id, out bool hasOrder)) return null;
        SnapshotLocation? retained = LocationRetention.Read(workspace).GetValueOrDefault(id);
        return retained is null ? null : new(retained, false, hasOrder);
    }

    /// <summary>Reads only shop names for the requested IDs under one gate acquisition, one SQLite connection,
    /// and at most one retention read.</summary>
    internal IReadOnlyDictionary<Guid, string> ReadLocationNames(IReadOnlySet<Guid> ids)
    {
        if (ids.Count == 0) return new Dictionary<Guid, string>();
        Gate.Wait();
        try { return ReadLocationNamesHeld(ids); }
        finally { Gate.Release(); }
    }

    /// <summary><see cref="ReadLocationNames"/> for a caller that already holds the store's gate.</summary>
    internal IReadOnlyDictionary<Guid, string> ReadLocationNamesHeld(IReadOnlySet<Guid> ids)
    {
        if (ids.Count == 0) return new Dictionary<Guid, string>();
        Dictionary<Guid, string> names = new(ids.Count);
        using (SqliteConnection connection = OpenRead())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT l.id, l.name
                FROM locations l JOIN active a ON a.generation=l.generation
                WHERE l.id IN (SELECT value FROM json_each($ids))
                """;
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read()) names[Guid.Parse(reader.GetString(0))] = reader.GetString(1);
        }

        bool hasMissing = false;
        foreach (Guid id in ids)
        {
            if (id != Guid.Empty && !names.ContainsKey(id))
            {
                hasMissing = true;
                break;
            }
        }
        if (hasMissing)
        {
            Dictionary<Guid, SnapshotLocation> retained = LocationRetention.Read(workspace);
            foreach (Guid id in ids)
            {
                if (id != Guid.Empty && !names.ContainsKey(id) && retained.TryGetValue(id, out SnapshotLocation? location))
                    names[id] = location.Name;
            }
        }
        return names;
    }

    /// <summary>Reads <see cref="HomeLocation"/> rows from the active snapshot for only the requested location IDs.</summary>
    public IReadOnlyDictionary<Guid, HomeLocation> ReadLocations(IReadOnlySet<Guid> ids)
    {
        if (ids.Count == 0) return new Dictionary<Guid, HomeLocation>();
        Dictionary<Guid, HomeLocation> locations = new(ids.Count);
        using SqliteConnection connection = OpenRead();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.id, l.name, l.town_name, l.customer_name
            FROM locations l JOIN active a ON a.generation=l.generation
            WHERE l.id IN (SELECT value FROM json_each($ids))
            """;
        command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            Guid id = Guid.Parse(reader.GetString(0));
            locations[id] = new(id, reader.GetString(1), reader.GetString(2), reader.GetString(3));
        }
        return locations;
    }

    // One statement binds the active pointer and the entire identity to the same generation.
    internal static SnapshotLocation? ReadAssignedLocation(SqliteConnection connection, Guid id)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.name, l.customer_id, l.customer_name, l.town_id, l.town_name,
                   l.county_name, l.eircode, l.main_contact, g.manifest
            FROM locations l JOIN active a ON a.generation=l.generation
            JOIN generations g ON g.id=l.generation WHERE l.id=$id
            """;
        command.Parameters.AddWithValue("$id", id.ToString());
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? new(id, reader.GetString(0), Guid.Parse(reader.GetString(1)), reader.GetString(2),
            new(Guid.Parse(reader.GetString(3)), reader.GetString(4), reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null :
                JsonSerializer.Deserialize<SnapshotContact>(reader.GetString(7), SnapshotContract.JsonOptions),
            ReadContactReplacement(reader.GetString(8), id)) : null;
    }
}
