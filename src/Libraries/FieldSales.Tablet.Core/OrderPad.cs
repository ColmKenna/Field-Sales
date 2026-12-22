using System.Collections;

namespace FieldSales.Tablet.Core;

/// <summary>A downloaded category as the Order Pad needs it.</summary>
public sealed record PadCategory(Guid Id, Guid? ParentId, string Name);

/// <summary>One category header on the Order Pad: its full breadcrumb, how many products sit beneath it at every depth,
/// its subcategories, then the products directly in it (shown as "In {Name} ({Here})").</summary>
public sealed record OrderPadCategory(Guid Id, string Name, string Breadcrumb, int Beneath,
    IReadOnlyList<OrderPadCategory> Subcategories, IReadOnlyList<ProductSearchResult> Products)
{
    public int Here => Products.Count;
}

/// <summary>The Order Pad's category tree (T-07, T7.3), built once from one snapshot's categories and products.</summary>
/// <remarks>Categories with nothing beneath them are left out, so a category holding only products the rep can't see leaves
/// no trace (T7.5). Subcategories sort by name; products by name, then code (both ignoring case and accents). Built without
/// recursion, so a deep tree can't exhaust the stack; a category in a parent cycle is never reached from a top-level one.</remarks>
public sealed class OrderPad
{
    private OrderPad(IReadOnlyList<OrderPadCategory> categories) => Categories = categories;

    public static OrderPad Empty { get; } = new([]);

    /// <summary>The top-level categories.</summary>
    public IReadOnlyList<OrderPadCategory> Categories { get; }

    public static OrderPad Build(IEnumerable<PadCategory> categories, IEnumerable<ProductSearchResult> products) =>
        Build(categories, products.Select(product =>
            (product, LocationSearchIndex.Normalize(product.Name), LocationSearchIndex.Normalize(product.Code))).ToArray());

    /// <summary>Builds the pad from products whose name and code are already normalized (<see cref="ProductSearchIndex"/> keeps
    /// them), so they aren't normalized again to sort. When <paramref name="resolve"/> is supplied, each category's products
    /// resolve lazily on read so collapsed categories do not price their items up front.</summary>
    internal static OrderPad Build(IEnumerable<PadCategory> categories,
        (ProductSearchResult Product, string Name, string Code)[] products,
        Func<int, ProductSearchResult>? resolve = null)
    {
        Dictionary<Guid, PadCategory> byId = [];
        foreach (PadCategory category in categories) byId[category.Id] = category;

        var (roots, children) = GroupCategories(byId);
        var direct = GroupProducts(products, byId);

        // Parents before children, each visited once, with the breadcrumb built on the way down.
        List<PadCategory> order = [];
        Dictionary<Guid, string> breadcrumbs = [];
        HashSet<Guid> visited = [];
        Stack<PadCategory> pending = new(roots);
        while (pending.Count > 0)
        {
            PadCategory category = pending.Pop();
            if (!visited.Add(category.Id)) continue;
            breadcrumbs[category.Id] = category.ParentId is Guid parent && breadcrumbs.TryGetValue(parent, out string? above)
                ? $"{above} > {category.Name}" : category.Name;
            order.Add(category);
            if (children.TryGetValue(category.Id, out var below))
                foreach (PadCategory child in below) pending.Push(child);
        }

        // Children before parents, so each header is assembled from finished subcategories.
        Dictionary<Guid, OrderPadCategory> built = [];
        for (int i = order.Count - 1; i >= 0; i--)
        {
            PadCategory category = order[i];
            OrderPadCategory[] subcategories = children.TryGetValue(category.Id, out var below)
                ? below.Where(child => built.ContainsKey(child.Id)).Select(child => built[child.Id])
                    .OrderBy(child => LocationSearchIndex.Normalize(child.Name), StringComparer.Ordinal).ThenBy(child => child.Id).ToArray()
                : [];
            IReadOnlyList<ProductSearchResult> here = [];
            if (direct.TryGetValue(category.Id, out List<int>? mine))
            {
                if (!IsSorted(mine, products))
                    mine.Sort((a, b) => CompareRows(products[a], products[b]));

                if (resolve is not null)
                {
                    here = new DeferredProductList(mine.ToArray(), resolve);
                }
                else
                {
                    ProductSearchResult[] directProducts = new ProductSearchResult[mine.Count];
                    for (int j = 0; j < mine.Count; j++) directProducts[j] = products[mine[j]].Product;
                    here = directProducts;
                }
            }
            int beneath = here.Count + subcategories.Sum(child => child.Beneath);
            if (beneath > 0) built[category.Id] = new(category.Id, category.Name, breadcrumbs[category.Id], beneath, subcategories, here);
        }

        return new(roots.Where(root => built.ContainsKey(root.Id)).Select(root => built[root.Id])
            .OrderBy(root => LocationSearchIndex.Normalize(root.Name), StringComparer.Ordinal).ThenBy(root => root.Id).ToArray());
    }

    private static (List<PadCategory> Roots, Dictionary<Guid, List<PadCategory>> Children) GroupCategories(
        Dictionary<Guid, PadCategory> byId)
    {
        Dictionary<Guid, List<PadCategory>> children = [];
        List<PadCategory> roots = [];
        foreach (PadCategory category in byId.Values)
        {
            if (category.ParentId is Guid parent && parent != category.Id && byId.ContainsKey(parent))
                (children.TryGetValue(parent, out var list) ? list : children[parent] = []).Add(category);
            else roots.Add(category);
        }
        return (roots, children);
    }

    private static Dictionary<Guid, List<int>> GroupProducts(
        (ProductSearchResult Product, string Name, string Code)[] products, Dictionary<Guid, PadCategory> byId)
    {
        Dictionary<Guid, List<int>> direct = [];
        for (int i = 0; i < products.Length; i++)
            if (products[i].Product.CategoryId is Guid category && byId.ContainsKey(category))
                (direct.TryGetValue(category, out List<int>? list) ? list : direct[category] = []).Add(i);
        return direct;
    }

    private static bool IsSorted(List<int> indices, (ProductSearchResult Product, string Name, string Code)[] products)
    {
        for (int i = 1; i < indices.Count; i++)
            if (CompareRows(products[indices[i - 1]], products[indices[i]]) > 0)
                return false;
        return true;
    }

    private static int CompareRows((ProductSearchResult Product, string Name, string Code) a,
        (ProductSearchResult Product, string Name, string Code) b)
    {
        int cmp = StringComparer.Ordinal.Compare(a.Name, b.Name);
        if (cmp != 0) return cmp;
        cmp = StringComparer.Ordinal.Compare(a.Code, b.Code);
        return cmp != 0 ? cmp : a.Product.Id.CompareTo(b.Product.Id);
    }

    private sealed class DeferredProductList(int[] indices, Func<int, ProductSearchResult> resolve) : IReadOnlyList<ProductSearchResult>
    {
        public int Count => indices.Length;

        public ProductSearchResult this[int index] => resolve(indices[index]);

        public IEnumerator<ProductSearchResult> GetEnumerator()
        {
            for (int i = 0; i < indices.Length; i++)
                yield return resolve(indices[i]);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
