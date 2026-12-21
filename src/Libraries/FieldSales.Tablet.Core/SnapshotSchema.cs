using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>SQLite schema definition, incremental migrations, and authoritative child table registry for snapshot storage.</summary>
internal static class SnapshotSchema
{
    private const int SchemaVersion = 8;

    // Format 8 (snapshot 1.9, T-8.5.1): the date each sent order was taken, and the lines removed from the accepted ones with
    // whether the shop was told. Rows keep the snapshot's order (rowid), which is each order's captured order.
    private const string RemovedLineSchema = """
        ALTER TABLE sent_orders ADD COLUMN taken_on TEXT;
        CREATE TABLE removed_lines(generation TEXT NOT NULL REFERENCES generations(id), order_id TEXT NOT NULL, line_id TEXT NOT NULL,
            product_name TEXT NOT NULL, reason TEXT NOT NULL, removed_utc TEXT NOT NULL, told_utc TEXT,
            PRIMARY KEY(generation, order_id, line_id));
        """;

    // Format 7 (snapshot 1.7, T-7.5.1): the status of the rep's own recent orders and what was despatched of each line, per day.
    private const string SentOrderSchema = """
        CREATE TABLE sent_orders(generation TEXT NOT NULL REFERENCES generations(id), order_id TEXT NOT NULL, location_id TEXT NOT NULL,
            status TEXT NOT NULL CHECK(status IN ('Pending','Held','Accepted','Rejected')), rejection_reason TEXT,
            CHECK(rejection_reason IS NULL OR status='Rejected'), PRIMARY KEY(generation, order_id));
        CREATE TABLE order_despatches(generation TEXT NOT NULL REFERENCES generations(id), order_id TEXT NOT NULL,
            line_id TEXT NOT NULL, despatched_on TEXT NOT NULL, quantity TEXT NOT NULL, PRIMARY KEY(generation, order_id, line_id, despatched_on));
        """;

    // Format 6 (snapshot 1.6, T-6.4.2): the tiers the customers of the rep's Locations hold, their terms, and quantity breaks.
    private const string PricingSchema = """
        CREATE TABLE price_tiers(generation TEXT NOT NULL REFERENCES generations(id), id TEXT NOT NULL, name TEXT NOT NULL,
            shape TEXT NOT NULL CHECK(shape IN ('Percentage','PriceList')), percent_off TEXT, PRIMARY KEY(generation, id));
        CREATE TABLE price_tier_terms(generation TEXT NOT NULL REFERENCES generations(id), tier_id TEXT NOT NULL,
            product_id TEXT NOT NULL, percent_off TEXT, fixed_price TEXT, CHECK((percent_off IS NULL) <> (fixed_price IS NULL)),
            PRIMARY KEY(generation, tier_id, product_id));
        CREATE TABLE customer_tiers(generation TEXT NOT NULL REFERENCES generations(id), customer_id TEXT NOT NULL,
            tier_id TEXT NOT NULL, PRIMARY KEY(generation, customer_id, tier_id));
        CREATE TABLE quantity_breaks(generation TEXT NOT NULL REFERENCES generations(id), product_id TEXT NOT NULL,
            from_quantity TEXT NOT NULL, price TEXT NOT NULL, PRIMARY KEY(generation, product_id, from_quantity));
        """;

    // Format 5 (snapshot 1.5, T-5.1.6): each recent order product's quantity on each recent Accepted Order, newest first.
    private const string QuantitySchema = """
        CREATE TABLE recent_order_quantities(generation TEXT NOT NULL REFERENCES generations(id), location_id TEXT NOT NULL,
            product_id TEXT NOT NULL, position INTEGER NOT NULL CHECK(position >= 0), quantity TEXT NOT NULL, unit TEXT NOT NULL,
            PRIMARY KEY(generation, location_id, product_id, position));
        """;

    // Format 4 (snapshot 1.4, T-5.1.5): the Low products a Location's most recent Call left unordered.
    private const string LastCallSchema = """
        CREATE TABLE last_call_low_lines(generation TEXT NOT NULL REFERENCES generations(id), location_id TEXT NOT NULL,
            call_id TEXT NOT NULL, called_on TEXT NOT NULL, product_id TEXT NOT NULL, PRIMARY KEY(generation, location_id, product_id));
        """;

    // Format 3 (snapshot 1.3, T-5.4.1): a Location's last Stock Check lines and the products on its recent Accepted Orders.
    private const string HistorySchema = """
        CREATE TABLE last_stock_check_lines(generation TEXT NOT NULL REFERENCES generations(id), location_id TEXT NOT NULL,
            product_id TEXT NOT NULL, PRIMARY KEY(generation, location_id, product_id));
        CREATE TABLE recent_order_lines(generation TEXT NOT NULL REFERENCES generations(id), location_id TEXT NOT NULL,
            product_id TEXT NOT NULL, PRIMARY KEY(generation, location_id, product_id));
        """;

    private const string AttributeSchema = """
        CREATE TABLE product_attributes(generation TEXT NOT NULL REFERENCES generations(id), product_id TEXT NOT NULL,
            position INTEGER NOT NULL CHECK(position >= 0), name TEXT NOT NULL, value TEXT NOT NULL,
            is_archived INTEGER NOT NULL CHECK(is_archived IN (0,1)), PRIMARY KEY(generation, product_id, position));
        """;

    private const string Schema = """
        CREATE TABLE generations(id TEXT PRIMARY KEY, state TEXT NOT NULL CHECK(state IN ('staged','complete','retired')),
            manifest TEXT NOT NULL, completed TEXT);
        CREATE TABLE active(singleton INTEGER PRIMARY KEY CHECK(singleton=1), generation TEXT NOT NULL REFERENCES generations(id));
        CREATE TABLE locations(generation TEXT NOT NULL REFERENCES generations(id), id TEXT NOT NULL, name TEXT NOT NULL,
            customer_id TEXT NOT NULL, customer_name TEXT NOT NULL, town_id TEXT NOT NULL, town_name TEXT NOT NULL,
            county_name TEXT NOT NULL, eircode TEXT, main_contact TEXT, PRIMARY KEY(generation, id));
        CREATE TABLE categories(generation TEXT NOT NULL REFERENCES generations(id), id TEXT NOT NULL, parent_id TEXT,
            name TEXT NOT NULL, PRIMARY KEY(generation, id));
        CREATE TABLE products(generation TEXT NOT NULL REFERENCES generations(id), id TEXT NOT NULL, code TEXT NOT NULL,
            name TEXT NOT NULL, category_id TEXT NOT NULL, unit TEXT NOT NULL, quantity_step TEXT, minimum_quantity TEXT,
            parent_product_id TEXT, PRIMARY KEY(generation, id));
        CREATE TABLE base_prices(generation TEXT NOT NULL REFERENCES generations(id), product_id TEXT NOT NULL,
            effective_from TEXT NOT NULL, amount TEXT NOT NULL, PRIMARY KEY(generation, product_id, effective_from));
        """;

    // Child tables are emptied before the generation row; the active pointer never names a retired generation.
    internal static readonly string[] ChildTables = ["removed_lines", "order_despatches", "sent_orders", "price_tier_terms", "price_tiers", "customer_tiers", "quantity_breaks",
        "recent_order_quantities", "last_call_low_lines", "last_stock_check_lines", "recent_order_lines", "product_attributes", "base_prices",
        "products", "categories", "locations"];

    internal static SqliteConnection Open(string snapshotPath)
    {
        SqliteConnection connection = SqliteEngine.Open(snapshotPath);
        try
        {
            using SqliteCommand version = connection.CreateCommand();
            version.CommandText = "PRAGMA user_version";
            // Older formats step up one at a time, keeping every generation; a new database gets the whole schema at once.
            long current = (long)version.ExecuteScalar()!;
            if (current == 1) { SqliteEngine.EnsureSchema(connection, 2, "", AttributeSchema); current = 2; }
            if (current == 2) { SqliteEngine.EnsureSchema(connection, 3, "", HistorySchema); current = 3; }
            if (current == 3) { SqliteEngine.EnsureSchema(connection, 4, "", LastCallSchema); current = 4; }
            if (current == 4) { SqliteEngine.EnsureSchema(connection, 5, "", QuantitySchema); current = 5; }
            if (current == 5) { SqliteEngine.EnsureSchema(connection, 6, "", PricingSchema); current = 6; }
            if (current == 6) SqliteEngine.EnsureSchema(connection, 7, "", SentOrderSchema);
            SqliteEngine.EnsureSchema(connection, SchemaVersion, Schema + AttributeSchema + HistorySchema + LastCallSchema + QuantitySchema
                + PricingSchema + SentOrderSchema + RemovedLineSchema, RemovedLineSchema);
        }
        catch { connection.Dispose(); throw; }
        return connection;
    }
}
