using System.Globalization;
using FieldSales.Catalogue.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

public sealed record OfflineProductRow(Guid Id, string Code, string Name)
{
    public Orderability Availability { get; init; } = StoredAvailability.Active.Orderability;
}
public sealed record OfflineProductPage(IReadOnlyList<OfflineProductRow> Products, bool HasNext);
public sealed record OfflineProductDetail(SnapshotProduct Product, IReadOnlyList<string> Breadcrumb,
    IReadOnlyList<SnapshotProductAttribute> Attributes);

/// <summary>Targeted metadata for a specific set of products from one active snapshot generation, without scanning or sorting
/// the full catalogue.</summary>
public sealed class SnapshotProductLookup
{
    private readonly IReadOnlyDictionary<Guid, ProductSearchResult> products;

    public SnapshotProductLookup(string? generation, IReadOnlyDictionary<Guid, ProductSearchResult> products)
    {
        Generation = generation;
        this.products = products;
    }

    public static SnapshotProductLookup Empty { get; } = new(null, new Dictionary<Guid, ProductSearchResult>());

    public string? Generation { get; }
    public int Count => products.Count;
    public bool Contains(Guid productId) => products.ContainsKey(productId);
    public ProductSearchResult? Find(Guid productId) => products.GetValueOrDefault(productId);
}

public sealed partial class SnapshotStore
{
    public const int ProductPageSize = 50;
    private const int ProductLookupChunkSize = 500;

    /// <summary>Reads active generation metadata, product fields and availability (plus today's base price when
    /// <paramref name="priceDay"/> is given) for only <paramref name="productIds"/> in one deferred transaction, using the
    /// <c>PRIMARY KEY(generation, id)</c> index on <c>products</c>.</summary>
    public SnapshotProductLookup ReadProductLookup(IReadOnlyCollection<Guid> productIds, DateOnly? priceDay = null)
    {
        using SqliteConnection connection = OpenRead();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT generation FROM active";
        string? generation = command.ExecuteScalar() as string;
        if (generation is null)
        {
            transaction.Commit();
            return SnapshotProductLookup.Empty;
        }

        Guid[] distinctIds = [.. productIds.Distinct()];
        if (distinctIds.Length == 0)
        {
            transaction.Commit();
            return new(generation, new Dictionary<Guid, ProductSearchResult>());
        }

        var availability = ReadAvailability(command);
        string? todayText = priceDay is DateOnly requested
            ? PriceDay(command, requested).ToString("O", CultureInfo.InvariantCulture)
            : null;
        Dictionary<Guid, ProductSearchResult> found = new(distinctIds.Length);

        for (int offset = 0; offset < distinctIds.Length; offset += ProductLookupChunkSize)
        {
            int count = Math.Min(ProductLookupChunkSize, distinctIds.Length - offset);
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$g", generation);
            if (todayText is not null) command.Parameters.AddWithValue("$today", todayText);

            string[] placeholders = new string[count];
            for (int i = 0; i < count; i++)
            {
                string parameter = $"$p{i}";
                placeholders[i] = parameter;
                command.Parameters.AddWithValue(parameter, distinctIds[offset + i].ToString());
            }

            string inClause = string.Join(", ", placeholders);
            command.CommandText = todayText is null
                ? $"""
                    SELECT p.id, p.code, p.name, p.unit, p.quantity_step, p.minimum_quantity
                    FROM products p
                    WHERE p.generation=$g AND p.id IN ({inClause})
                    """
                : $"""
                    SELECT p.id, p.code, p.name, p.unit, p.quantity_step, p.minimum_quantity,
                           (SELECT b.amount FROM base_prices b WHERE b.generation=p.generation AND b.product_id=p.id AND b.effective_from <= $today
                            ORDER BY b.effective_from DESC LIMIT 1)
                    FROM products p
                    WHERE p.generation=$g AND p.id IN ({inClause})
                    """;

            using SqliteDataReader rows = command.ExecuteReader();
            while (rows.Read())
            {
                Guid id = Guid.Parse(rows.GetString(0));
                decimal? price = todayText is null ? null : Number(rows, 6);
                found[id] = new(id, rows.GetString(1), rows.GetString(2), "", rows.GetString(3), price,
                    QuantityStep: Number(rows, 4), MinimumQuantity: Number(rows, 5))
                {
                    Availability = availability.GetValueOrDefault(id, StoredAvailability.Active).Orderability
                };
            }
        }

        transaction.Commit();
        return new(generation, found);
    }

    /// <summary>Product identities in one active generation, excluding retained recovery copies.</summary>
    public IReadOnlySet<Guid> ReadProductIds()
    {
        using SqliteConnection connection = OpenRead();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT p.id FROM products p JOIN active a ON a.generation=p.generation";
        using SqliteDataReader reader = command.ExecuteReader();
        HashSet<Guid> ids = [];
        while (reader.Read()) ids.Add(Guid.Parse(reader.GetString(0)));
        return ids;
    }

    /// <summary>A bounded page from the active generation, with no online lookup.</summary>
    public OfflineProductPage ReadProducts(int page)
    {
        if (page < 0 || page > int.MaxValue / ProductPageSize) throw new ArgumentOutOfRangeException(nameof(page));
        using SqliteConnection connection = OpenRead();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        var availability = ReadAvailability(command);
        command.CommandText = """
            SELECT p.id, p.code, p.name FROM products p JOIN active a ON a.generation=p.generation
            ORDER BY p.code COLLATE NOCASE, p.id LIMIT $limit OFFSET $offset
            """;
        command.Parameters.AddWithValue("$limit", ProductPageSize + 1);
        command.Parameters.AddWithValue("$offset", page * ProductPageSize);
        using SqliteDataReader reader = command.ExecuteReader();
        List<OfflineProductRow> products = [];
        while (reader.Read())
        {
            Guid id = Guid.Parse(reader.GetString(0));
            products.Add(new(id, reader.GetString(1), reader.GetString(2))
                { Availability = availability.GetValueOrDefault(id, StoredAvailability.Active).Orderability });
        }
        bool hasNext = products.Count > ProductPageSize;
        if (hasNext) products.RemoveAt(ProductPageSize);
        return new(products, hasNext);
    }

    /// <summary>Reads a product and its facts from one active generation, even if Sync activates another during the read.</summary>
    public OfflineProductDetail? ReadProduct(Guid id)
    {
        using SqliteConnection connection = OpenRead();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT p.generation, p.code, p.name, p.category_id, p.unit, p.quantity_step, p.minimum_quantity, p.parent_product_id
            FROM products p JOIN active a ON a.generation=p.generation WHERE p.id=$id
            """;
        command.Parameters.AddWithValue("$id", id.ToString());
        SnapshotProduct product;
        string generation;
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            if (!reader.Read()) return null;
            generation = reader.GetString(0);
            product = new(id, reader.GetString(1), reader.GetString(2), Guid.Parse(reader.GetString(3)), reader.GetString(4),
                Number(reader, 5), Number(reader, 6), reader.IsDBNull(7) ? null : Guid.Parse(reader.GetString(7)));
        }
        product = WithAvailability(command, product);
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$g", generation);
        command.Parameters.AddWithValue("$id", id.ToString());
        command.CommandText = "SELECT position, name, value, is_archived FROM product_attributes WHERE generation=$g AND product_id=$id ORDER BY position";
        List<SnapshotProductAttribute> attributes = [];
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read()) attributes.Add(new(id, reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
        List<string> breadcrumb = ReadBreadcrumb(connection, transaction, generation, product.CategoryId);
        transaction.Commit();
        return new(product, breadcrumb, attributes);
    }

    /// <summary>A category's path from the root, read from one generation inside the caller's transaction.</summary>
    private static List<string> ReadBreadcrumb(SqliteConnection connection, SqliteTransaction transaction, string generation, Guid categoryId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT parent_id, name FROM categories WHERE generation=$g AND id=$category";
        command.Parameters.AddWithValue("$g", generation);
        command.Parameters.AddWithValue("$category", categoryId.ToString());
        List<string> breadcrumb = [];
        HashSet<Guid> visited = [];
        Guid? category = categoryId;
        while (category is Guid current && visited.Add(current))
        {
            command.Parameters["$category"].Value = current.ToString();
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read()) break;
            breadcrumb.Insert(0, reader.GetString(1));
            category = reader.IsDBNull(0) ? null : Guid.Parse(reader.GetString(0));
        }
        return breadcrumb;
    }

    private static decimal? Number(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null
        : decimal.Parse(reader.GetString(column), CultureInfo.InvariantCulture);
}
