using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>One pre-built insert command and reusable parameter set per table for a staged import,
/// created on first use so SQLite prepares each statement once without per-row parameter allocations.</summary>
internal sealed class SnapshotImportCommands(SqliteConnection connection, string generation) : IDisposable
{
    private readonly List<PreparedInsert> created = [];
    private PreparedInsert? locations, categories, products, productAttributes, basePrices,
        lastStockCheckLines, recentOrderLines, recentOrderQuantities, lastCallLowLines,
        priceTiers, priceTierTerms, customerTiers, quantityBreaks,
        sentOrders, orderDespatches, removedLines;

    internal PreparedInsert Locations => locations ??= Create(
        """
        INSERT INTO locations(generation, id, name, customer_id, customer_name, town_id, town_name, county_name, eircode, main_contact)
        VALUES($g, $id, $name, $customer, $customerName, $town, $townName, $county, $eircode, $contact)
        """,
        "$id", "$name", "$customer", "$customerName", "$town", "$townName", "$county", "$eircode", "$contact");

    internal PreparedInsert Categories => categories ??= Create(
        "INSERT INTO categories(generation, id, parent_id, name) VALUES($g, $id, $parent, $name)",
        "$id", "$parent", "$name");

    internal PreparedInsert Products => products ??= Create(
        """
        INSERT INTO products(generation, id, code, name, category_id, unit, quantity_step, minimum_quantity, parent_product_id)
        VALUES($g, $id, $code, $name, $category, $unit, $step, $minimum, $parent)
        """,
        "$id", "$code", "$name", "$category", "$unit", "$step", "$minimum", "$parent");

    internal PreparedInsert ProductAttributes => productAttributes ??= Create(
        """
        INSERT INTO product_attributes(generation, product_id, position, name, value, is_archived)
        VALUES($g, $product, $position, $name, $value, $archived)
        """,
        "$product", "$position", "$name", "$value", "$archived");

    internal PreparedInsert BasePrices => basePrices ??= Create(
        "INSERT INTO base_prices(generation, product_id, effective_from, amount) VALUES($g, $product, $from, $amount)",
        "$product", "$from", "$amount");

    internal PreparedInsert LastStockCheckLines => lastStockCheckLines ??= Create(
        "INSERT INTO last_stock_check_lines(generation, location_id, product_id) VALUES($g, $location, $product)",
        "$location", "$product");

    internal PreparedInsert RecentOrderLines => recentOrderLines ??= Create(
        "INSERT INTO recent_order_lines(generation, location_id, product_id) VALUES($g, $location, $product)",
        "$location", "$product");

    internal PreparedInsert RecentOrderQuantities => recentOrderQuantities ??= Create(
        """
        INSERT INTO recent_order_quantities(generation, location_id, product_id, position, quantity, unit)
        VALUES($g, $location, $product, $position, $quantity, $unit)
        """,
        "$location", "$product", "$position", "$quantity", "$unit");

    internal PreparedInsert LastCallLowLines => lastCallLowLines ??= Create(
        """
        INSERT INTO last_call_low_lines(generation, location_id, call_id, called_on, product_id)
        VALUES($g, $location, $call, $on, $product)
        """,
        "$location", "$call", "$on", "$product");

    internal PreparedInsert PriceTiers => priceTiers ??= Create(
        "INSERT INTO price_tiers(generation, id, name, shape, percent_off) VALUES($g, $id, $name, $shape, $percent)",
        "$id", "$name", "$shape", "$percent");

    internal PreparedInsert PriceTierTerms => priceTierTerms ??= Create(
        """
        INSERT INTO price_tier_terms(generation, tier_id, product_id, percent_off, fixed_price)
        VALUES($g, $tier, $product, $percent, $fixed)
        """,
        "$tier", "$product", "$percent", "$fixed");

    internal PreparedInsert CustomerTiers => customerTiers ??= Create(
        "INSERT INTO customer_tiers(generation, customer_id, tier_id) VALUES($g, $customer, $tier)",
        "$customer", "$tier");

    internal PreparedInsert QuantityBreaks => quantityBreaks ??= Create(
        "INSERT INTO quantity_breaks(generation, product_id, from_quantity, price) VALUES($g, $product, $from, $price)",
        "$product", "$from", "$price");

    internal PreparedInsert SentOrders => sentOrders ??= Create(
        """
        INSERT INTO sent_orders(generation, order_id, location_id, status, rejection_reason, taken_on)
        VALUES($g, $order, $location, $status, $reason, $taken)
        """,
        "$order", "$location", "$status", "$reason", "$taken");

    internal PreparedInsert OrderDespatches => orderDespatches ??= Create(
        "INSERT INTO order_despatches(generation, order_id, line_id, despatched_on, quantity) VALUES($g, $order, $line, $on, $quantity)",
        "$order", "$line", "$on", "$quantity");

    internal PreparedInsert RemovedLines => removedLines ??= Create(
        """
        INSERT INTO removed_lines(generation, order_id, line_id, product_name, reason, removed_utc, told_utc)
        VALUES($g, $order, $line, $product, $reason, $removed, $told)
        """,
        "$order", "$line", "$product", "$reason", "$removed", "$told");

    private PreparedInsert Create(string sql, params ReadOnlySpan<string> parameterNames)
    {
        PreparedInsert insert = new(connection, generation, sql, parameterNames);
        created.Add(insert);
        return insert;
    }

    public void Dispose()
    {
        foreach (PreparedInsert insert in created) insert.Dispose();
        created.Clear();
    }
}

/// <summary>Prepared SQLite insert statement with reusable bound parameters.</summary>
internal sealed class PreparedInsert : IDisposable
{
    private static readonly object BoxedZero = 0;
    private static readonly object BoxedOne = 1;

    private readonly SqliteCommand command;
    private readonly SqliteParameter[] parameters;

    internal PreparedInsert(SqliteConnection connection, string generation, string sql, params ReadOnlySpan<string> parameterNames)
    {
        command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$g", generation);
        parameters = new SqliteParameter[parameterNames.Length];
        for (int i = 0; i < parameterNames.Length; i++)
        {
            SqliteParameter parameter = command.CreateParameter();
            parameter.ParameterName = parameterNames[i];
            parameter.Value = DBNull.Value;
            command.Parameters.Add(parameter);
            parameters[i] = parameter;
        }
        command.Prepare();
    }

    internal SqliteCommand For(SqliteTransaction transaction)
    {
        command.Transaction = transaction;
        return command;
    }

    internal void Set(int index, object? value) => parameters[index].Value = value ?? DBNull.Value;
    internal void SetBoolAsInt(int index, bool value) => parameters[index].Value = value ? BoxedOne : BoxedZero;

    public void Dispose() => command.Dispose();
}
