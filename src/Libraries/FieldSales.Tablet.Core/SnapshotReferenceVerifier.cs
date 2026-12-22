using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>Refuses a staged generation whose rows name a product, Location, order, or tier it does not carry.</summary>
internal static class SnapshotReferenceVerifier
{
    private static readonly string[] StockHistoryTables = ["last_stock_check_lines", "recent_order_lines", "last_call_low_lines"];

    internal static void Verify(SqliteConnection connection, string generation)
    {
        using SqliteCommand references = connection.CreateCommand();
        references.Parameters.AddWithValue("$g", generation);
        VerifyProductAttributes(references);
        VerifyStockHistory(references);
        VerifyPricing(references);
        VerifySentOrders(references);
        VerifyRemovedLines(references);
    }

    private static void VerifyProductAttributes(SqliteCommand references) =>
        FailIfExists(references,
            """
            SELECT EXISTS(SELECT 1 FROM product_attributes v LEFT JOIN products p
                ON p.generation=v.generation AND p.id=v.product_id WHERE v.generation=$g AND p.id IS NULL)
            """,
            "An attribute refers to a product outside this snapshot.");

    // History rows (1.3) and the last Call's gaps (1.4) must name a Location and a product this snapshot carries.
    private static void VerifyStockHistory(SqliteCommand references)
    {
        foreach (string table in StockHistoryTables)
        {
            FailIfExists(references,
                $"""
                SELECT EXISTS(SELECT 1 FROM {table} h
                    LEFT JOIN products p ON p.generation=h.generation AND p.id=h.product_id
                    LEFT JOIN locations l ON l.generation=h.generation AND l.id=h.location_id
                    WHERE h.generation=$g AND (p.id IS NULL OR l.id IS NULL))
                """,
                "A stock history row refers to a Location or product outside this snapshot.");
        }
        FailIfExists(references,
            """
            SELECT EXISTS(SELECT 1 FROM last_call_low_lines WHERE generation=$g
                GROUP BY location_id HAVING COUNT(DISTINCT call_id) > 1 OR COUNT(DISTINCT called_on) > 1)
            """,
            "A Location's last Call gaps name more than one Call.");
    }

    // 1.6: a term names a tier and a product this snapshot carries; a held tier is one it carries; a break's product too.
    private static void VerifyPricing(SqliteCommand references) =>
        FailIfExists(references,
            """
            SELECT EXISTS(SELECT 1 FROM price_tier_terms t
                LEFT JOIN price_tiers r ON r.generation=t.generation AND r.id=t.tier_id
                LEFT JOIN products p ON p.generation=t.generation AND p.id=t.product_id
                WHERE t.generation=$g AND (r.id IS NULL OR p.id IS NULL))
            OR EXISTS(SELECT 1 FROM customer_tiers c LEFT JOIN price_tiers r ON r.generation=c.generation AND r.id=c.tier_id
                WHERE c.generation=$g AND r.id IS NULL)
            OR EXISTS(SELECT 1 FROM quantity_breaks b LEFT JOIN products p ON p.generation=b.generation AND p.id=b.product_id
                WHERE b.generation=$g AND p.id IS NULL)
            OR EXISTS(SELECT 1 FROM price_tier_terms t JOIN price_tiers r ON r.generation=t.generation AND r.id=t.tier_id
                WHERE t.generation=$g AND r.shape='PriceList' AND t.fixed_price IS NULL)
            """,
            "A tier, term or break refers to something outside this snapshot.");

    // 1.7: a sent order is at a Location this snapshot carries; a despatch is of an Accepted sent order it carries.
    private static void VerifySentOrders(SqliteCommand references) =>
        FailIfExists(references,
            """
            SELECT EXISTS(SELECT 1 FROM sent_orders o LEFT JOIN locations l ON l.generation=o.generation AND l.id=o.location_id
                WHERE o.generation=$g AND l.id IS NULL)
            OR EXISTS(SELECT 1 FROM order_despatches d
                LEFT JOIN sent_orders o ON o.generation=d.generation AND o.order_id=d.order_id
                WHERE d.generation=$g AND (o.order_id IS NULL OR o.status <> 'Accepted'))
            """,
            "A sent order or despatch refers to something outside this snapshot.");

    // 1.9: a removed line is on an Accepted sent order this snapshot carries.
    private static void VerifyRemovedLines(SqliteCommand references) =>
        FailIfExists(references,
            """
            SELECT EXISTS(SELECT 1 FROM removed_lines r
                LEFT JOIN sent_orders o ON o.generation=r.generation AND o.order_id=r.order_id
                WHERE r.generation=$g AND (o.order_id IS NULL OR o.status <> 'Accepted'))
            """,
            "A removed line refers to an order outside this snapshot.");

    private static void FailIfExists(SqliteCommand references, string sql, string message)
    {
        references.CommandText = sql;
        if ((long)references.ExecuteScalar()! != 0)
            throw new InvalidDataException(message);
    }
}
