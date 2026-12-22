using System.Globalization;
using FieldSales.Catalogue.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>A downloaded product as Order entry lists it: its breadcrumb and its price today (null when nothing prices it, so it
/// cannot be ordered). <paramref name="CategoryId"/> places it on the Order Pad.</summary>
/// <param name="Price">The base price in effect today; for a shop, the price its customer gets (WI-064, <see cref="LocationPrices.Apply"/>).</param>
/// <param name="ListPrice">The base price in effect today, kept when <paramref name="Price"/> is a shop's price; null means it is
/// <paramref name="Price"/>.</param>
public sealed record ProductSearchResult(Guid Id, string Code, string Name, string Breadcrumb, string Unit, decimal? Price,
    Guid? CategoryId = null, decimal? QuantityStep = null, decimal? MinimumQuantity = null, decimal? ListPrice = null)
{
    public Orderability Availability { get; init; } = StoredAvailability.Active.Orderability;
}

/// <summary>The first <see cref="ProductSearchIndex.MaximumResults"/> matches, and how many matched in all.</summary>
public sealed record ProductSearchOutcome(IReadOnlyList<ProductSearchResult> Results, int Total);

/// <summary>An immutable, rep-local projection of one active snapshot's products. No network or persisted schema.</summary>
/// <remarks>Matching ignores case and accents. Every word typed must appear in the product's name or code.</remarks>
public sealed class ProductSearchIndex
{
    public const int MaximumResults = 50;
    private readonly (ProductSearchResult Product, string Name, string Code)[] rows;
    private readonly Dictionary<Guid, int> products;
    private readonly IReadOnlyList<PadCategory> categories;
    private readonly Func<ProductSearchResult, ProductSearchResult>? priceResolver;
    private ProductSearchResult?[]? pricedCache;
    private OrderPad? pad;

    /// <summary>The same index with each product changed by <paramref name="price"/>: a shop's prices (WI-064). A change that
    /// leaves every product's name, code and breadcrumb alone keeps the index's order and search keys rather than building them
    /// again.</summary>
    public ProductSearchIndex WithPrices(Func<ProductSearchResult, ProductSearchResult> price)
    {
        var repriced = new (ProductSearchResult Product, string Name, string Code)[rows.Length];
        bool keysKept = true;
        for (int i = 0; i < rows.Length; i++)
        {
            ProductSearchResult before = ProductAt(i), after = price(before);
            keysKept &= after.Id == before.Id && after.Name == before.Name && after.Code == before.Code && after.Breadcrumb == before.Breadcrumb;
            repriced[i] = (after, rows[i].Name, rows[i].Code);
        }
        return keysKept ? new(Generation, repriced, categories) : new(Generation, repriced.Select(row => row.Product), categories);
    }

    /// <summary>A priced view over this index that shares its rows, lookup map and categories, resolving each product on first
    /// read. Safe only when <paramref name="price"/> leaves Id, Name, Code, Breadcrumb and CategoryId unchanged.</summary>
    internal ProductSearchIndex WithDeferredPrices(Func<ProductSearchResult, ProductSearchResult> price)
    {
        Func<ProductSearchResult, ProductSearchResult> combined = priceResolver is null
            ? price
            : product => price(priceResolver(product));
        return new(Generation, rows, products, categories, combined);
    }

    private ProductSearchIndex(string? generation, (ProductSearchResult Product, string Name, string Code)[] rows,
        Dictionary<Guid, int> products, IReadOnlyList<PadCategory> categories,
        Func<ProductSearchResult, ProductSearchResult> priceResolver)
    {
        Generation = generation;
        this.rows = rows;
        this.products = products;
        this.categories = categories;
        this.priceResolver = priceResolver;
    }

    private ProductSearchIndex(string? generation, (ProductSearchResult Product, string Name, string Code)[] sortedRows,
        IReadOnlyList<PadCategory> categories)
    {
        Generation = generation;
        rows = sortedRows;
        this.categories = categories;
        products = BuildProductMap(rows);
    }

    public ProductSearchIndex(string? generation, IEnumerable<ProductSearchResult> products, IEnumerable<PadCategory>? categories = null)
    {
        this.categories = categories?.ToArray() ?? [];
        Generation = generation;
        rows = BuildRows(products);
        Dictionary<string, string> normalizedBreadcrumbs = new(StringComparer.Ordinal);
        string NormalizeBreadcrumb(string breadcrumb)
        {
            if (!normalizedBreadcrumbs.TryGetValue(breadcrumb, out string? normalized))
                normalizedBreadcrumbs[breadcrumb] = normalized = LocationSearchIndex.Normalize(breadcrumb);
            return normalized;
        }
        Array.Sort(rows, (a, b) =>
        {
            int cmp = StringComparer.Ordinal.Compare(a.Name, b.Name);
            if (cmp != 0) return cmp;
            cmp = StringComparer.Ordinal.Compare(NormalizeBreadcrumb(a.Product.Breadcrumb), NormalizeBreadcrumb(b.Product.Breadcrumb));
            if (cmp != 0) return cmp;
            cmp = StringComparer.Ordinal.Compare(a.Code, b.Code);
            return cmp != 0 ? cmp : a.Product.Id.CompareTo(b.Product.Id);
        });
        this.products = BuildProductMap(rows);
    }

    private static (ProductSearchResult Product, string Name, string Code)[] BuildRows(IEnumerable<ProductSearchResult> products)
    {
        if (products is IReadOnlyCollection<ProductSearchResult> collection)
        {
            var result = new (ProductSearchResult Product, string Name, string Code)[collection.Count];
            int i = 0;
            foreach (ProductSearchResult product in collection)
                result[i++] = (product, LocationSearchIndex.Normalize(product.Name), LocationSearchIndex.Normalize(product.Code));
            return result;
        }
        List<(ProductSearchResult Product, string Name, string Code)> list = [];
        foreach (ProductSearchResult product in products)
            list.Add((product, LocationSearchIndex.Normalize(product.Name), LocationSearchIndex.Normalize(product.Code)));
        return list.ToArray();
    }

    private static Dictionary<Guid, int> BuildProductMap((ProductSearchResult Product, string Name, string Code)[] rows)
    {
        Dictionary<Guid, int> map = new(rows.Length);
        for (int i = 0; i < rows.Length; i++) map.Add(rows[i].Product.Id, i);
        return map;
    }

    private ProductSearchResult?[] EnsureCache()
    {
        ProductSearchResult?[]? cache = Volatile.Read(ref pricedCache);
        if (cache is not null) return cache;
        ProductSearchResult?[] created = new ProductSearchResult?[rows.Length];
        return Interlocked.CompareExchange(ref pricedCache, created, null) ?? created;
    }

    internal ProductSearchResult ProductAt(int index)
    {
        if (priceResolver is null) return rows[index].Product;
        ProductSearchResult?[] cache = EnsureCache();
        if (Volatile.Read(ref cache[index]) is { } cached) return cached;
        ProductSearchResult resolved = priceResolver(rows[index].Product);
        return Interlocked.CompareExchange(ref cache[index], resolved, null) ?? resolved;
    }

    public string? Generation { get; }
    public int Count => rows.Length;
    public bool Contains(Guid productId) => products.ContainsKey(productId);

    /// <summary>The downloaded product with this id, or null when it isn't on the current snapshot.</summary>
    public ProductSearchResult? Find(Guid productId) =>
        products.TryGetValue(productId, out int index) ? ProductAt(index) : null;

    /// <summary>The same products by category, built on first use. Like the index, it is never changed afterwards.</summary>
    public OrderPad Pad
    {
        get
        {
            if (Volatile.Read(ref pad) is { } existing) return existing;
            OrderPad built = OrderPad.Build(categories, rows, priceResolver is null ? null : ProductAt);
            return Interlocked.CompareExchange(ref pad, built, null) ?? built;
        }
    }

    public ProductSearchOutcome Search(string? query)
    {
        string[] terms = Terms(query);
        if (terms.Length == 0) return new([], 0);
        List<ProductSearchResult> matches = [];
        int total = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            (_, string name, string code) = rows[i];
            bool matched = true;
            for (int t = 0; t < terms.Length; t++)
            {
                string term = terms[t];
                if (!name.Contains(term, StringComparison.Ordinal) && !code.Contains(term, StringComparison.Ordinal))
                {
                    matched = false;
                    break;
                }
            }
            if (!matched) continue;
            total++;
            if (matches.Count < MaximumResults) matches.Add(ProductAt(i));
        }
        return new(matches, total);
    }

    /// <summary>The words typed, ignoring case and accents; empty when nothing is typed.</summary>
    public static string[] Terms(string? query) => string.IsNullOrWhiteSpace(query) ? []
        : LocationSearchIndex.Normalize(query.Trim()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether this product matches as <see cref="Search"/> would match it: every word in its name or code. No words
    /// match everything.</summary>
    public static bool Matches(ProductSearchResult product, IReadOnlyCollection<string> terms)
    {
        if (terms.Count == 0) return true;
        string name = LocationSearchIndex.Normalize(product.Name), code = LocationSearchIndex.Normalize(product.Code);
        return terms.All(term => name.Contains(term, StringComparison.Ordinal) || code.Contains(term, StringComparison.Ordinal));
    }
}

public sealed partial class SnapshotStore
{
    /// <summary>Reads the generation, categories, products and today's prices in one transaction, so a
    /// concurrent Sync cannot mix copies. The price is the newest one on or before <paramref name="today"/> (the business day), or
    /// on or before the snapshot's build day when the tablet's clock is set before it (WI-059 D2).</summary>
    public ProductSearchIndex ReadProductIndex(DateOnly today)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        DateOnly day = PriceDay(command, today);
        command.CommandText = "SELECT generation FROM active";
        string? generation = command.ExecuteScalar() as string;
        List<ProductSearchResult> products = [];
        if (generation is not null)
        {
            var availability = ReadAvailability(command);
            Dictionary<Guid, (Guid? Parent, string Name)> categories = [];
            List<PadCategory> padCategories = [];
            command.CommandText = "SELECT id, parent_id, name FROM categories WHERE generation=$g";
            command.Parameters.AddWithValue("$g", generation);
            using (SqliteDataReader reader = command.ExecuteReader())
                while (reader.Read())
                {
                    PadCategory category = new(Guid.Parse(reader.GetString(0)), reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)), reader.GetString(2));
                    categories[category.Id] = (category.ParentId, category.Name);
                    padCategories.Add(category);
                }

            Dictionary<Guid, string> paths = [];
            string Path(Guid category)
            {
                if (paths.TryGetValue(category, out string? known)) return known;
                List<string> names = [];
                HashSet<Guid> visited = [];
                for (Guid? current = category; current is Guid id && visited.Add(id) && categories.TryGetValue(id, out var node); current = node.Parent)
                    names.Insert(0, node.Name);
                return paths[category] = string.Join(" > ", names);
            }

            command.CommandText = """
                SELECT p.id, p.code, p.name, p.category_id, p.unit,
                       (SELECT b.amount FROM base_prices b WHERE b.generation=p.generation AND b.product_id=p.id AND b.effective_from <= $today
                        ORDER BY b.effective_from DESC LIMIT 1), p.quantity_step, p.minimum_quantity
                FROM products p WHERE p.generation=$g
                """;
            command.Parameters.AddWithValue("$today", day.ToString("O", CultureInfo.InvariantCulture));
            using SqliteDataReader rows = command.ExecuteReader();
            while (rows.Read())
            {
                Guid category = Guid.Parse(rows.GetString(3));
                Guid id = Guid.Parse(rows.GetString(0));
                products.Add(new(id, rows.GetString(1), rows.GetString(2), Path(category),
                    rows.GetString(4), Number(rows, 5), category, Number(rows, 6), Number(rows, 7))
                    { Availability = availability.GetValueOrDefault(id, StoredAvailability.Active).Orderability });
            }
            transaction.Commit();
            return new(generation, products, padCategories);
        }
        transaction.Commit();
        return new(generation, products);
    }
}
