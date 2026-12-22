using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>A line taken off one of the rep's accepted orders, as the last Sync carried it (snapshot 1.9, T-8.5.1).
/// <see cref="ToldUtc"/> is the server's record of when the rep told the shop, before this tablet's own told records.</summary>
public sealed record RemovedOrderLine(Guid LineId, string ProductName, string Reason, DateTimeOffset RemovedUtc, DateTimeOffset? ToldUtc);

/// <summary>One of the rep's accepted orders with lines taken off it, at a Location the snapshot carries.</summary>
public sealed record OrderWithRemovedLines(Guid OrderId, Guid LocationId, string LocationName, DateOnly? TakenOn,
    IReadOnlyList<RemovedOrderLine> Lines);

public sealed partial class SnapshotStore
{
    /// <summary>The active snapshot's orders with removed lines, oldest taken first, each order's lines in captured order. Empty with
    /// no snapshot, or one from before 1.9.</summary>
    public IReadOnlyList<OrderWithRemovedLines> ReadRemovedLines()
    {
        if (!File.Exists(workspace.SnapshotPath)) return [];
        using SqliteConnection connection = OpenRead();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.order_id, o.location_id, l.name, o.taken_on, r.line_id, r.product_name, r.reason, r.removed_utc, r.told_utc
            FROM active a JOIN generations g ON g.id=a.generation AND g.state='complete'
            JOIN removed_lines r ON r.generation=a.generation
            JOIN sent_orders o ON o.generation=r.generation AND o.order_id=r.order_id
            JOIN locations l ON l.generation=o.generation AND l.id=o.location_id
            ORDER BY o.taken_on, l.name COLLATE NOCASE, r.order_id, r.rowid
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        List<OrderWithRemovedLines> orders = [];
        List<RemovedOrderLine>? lines = null;
        while (reader.Read())
        {
            Guid orderId = Guid.Parse(reader.GetString(0));
            if (orders.Count == 0 || orders[^1].OrderId != orderId)
            {
                lines = [];
                orders.Add(new(orderId, Guid.Parse(reader.GetString(1)), reader.GetString(2),
                    reader.IsDBNull(3) ? null : DateOnly.ParseExact(reader.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture), lines));
            }
            lines!.Add(new(Guid.Parse(reader.GetString(4)), reader.GetString(5), reader.GetString(6), Time(reader.GetString(7)),
                reader.IsDBNull(8) ? null : Time(reader.GetString(8))));
        }
        return orders;
    }

    private static DateTimeOffset Time(string stored) => DateTimeOffset.Parse(stored, CultureInfo.InvariantCulture);
}
