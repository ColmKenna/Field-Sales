using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

public static class ProductSearchQuery
{
    // Longer than any code, product, brand or supplier name, so nothing could match.
    private const int LongestMatchableQuery = 400;
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 200;

    public static async Task<IResult> SearchAsync(string? q, Guid? categoryId, Guid? brandId,
        int? page, int? pageSize, bool? includeChoices,
        CatalogueDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        (int effectivePage, int effectivePageSize) = NormalizePaging(page, pageSize);
        bool loadChoices = includeChoices is not false;
        SearchContext? context = await LoadSearchContextAsync(categoryId, brandId, loadChoices, db, cancellationToken);
        if (context is null) return Results.NotFound();

        string query = (q ?? string.Empty).Trim();
        if (query.Length > LongestMatchableQuery)
            return Results.Ok(await BuildOverlongQueryResponseAsync(loadChoices, context, effectivePage, effectivePageSize, db, cancellationToken));

        IQueryable<Product> products = await BuildFilteredQueryAsync(db, categoryId, brandId, query, context.Categories, cancellationToken);
        (int totalCount, ProductMatchRow[] matches) = await LoadPagedMatchesAsync(products, effectivePage, effectivePageSize, cancellationToken);

        DateOnly today = ProductEndpoints.Today(clock);
        Dictionary<Guid, ProductPriceItem> pricesByProduct = await LoadLatestBasePricesAsync(db, matches, today, cancellationToken);
        Dictionary<Guid, ProductReferenceItem> byBrand = await ResolveBrandsByIdAsync(db, context.Brands, matches, cancellationToken);
        (List<Category>? categories, CategoryTree? tree) = await LoadCategoriesForOutputAsync(loadChoices, context.Categories, matches, db, cancellationToken);
        Dictionary<Guid, FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment[]> breadcrumbs = BuildBreadcrumbs(matches, tree);
        ProductSearchItem[] items = ProjectSearchItems(matches, breadcrumbs, byBrand, pricesByProduct, today);
        return Results.Ok(BuildSearchResponse(items, loadChoices, categories, tree, context.Brands, totalCount, effectivePage, effectivePageSize));
    }

    private static (int Page, int PageSize) NormalizePaging(int? page, int? pageSize)
    {
        int effectivePageSize = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaximumPageSize);
        int effectivePage = Math.Clamp(page ?? 1, 1, int.MaxValue / effectivePageSize);
        return (effectivePage, effectivePageSize);
    }

    private static async Task<SearchContext?> LoadSearchContextAsync(Guid? categoryId, Guid? brandId, bool loadChoices,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        ProductReferenceItem[]? brands = loadChoices
            ? await db.Brands.AsNoTracking().OrderBy(brand => brand.Name).ThenBy(brand => brand.Id)
                .Select(brand => new ProductReferenceItem(brand.Id, brand.Name, brand.IsArchived)).ToArrayAsync(cancellationToken)
            : null;
        // The category filter needs the tree first; otherwise it is read after the products, so a category added meanwhile is in it.
        List<Category>? categories = categoryId is null ? null : await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        if (categoryId is Guid category && !categories!.Any(item => item.Id == category))
            return null;
        if (brandId is Guid brand)
        {
            bool brandExists = brands is not null
                ? brands.Any(item => item.Id == brand)
                : await db.Brands.AsNoTracking().AnyAsync(item => item.Id == brand, cancellationToken);
            if (!brandExists) return null;
        }
        return new SearchContext(brands, categories);
    }

    private static async Task<ProductSearchResponse> BuildOverlongQueryResponseAsync(bool loadChoices, SearchContext context,
        int effectivePage, int effectivePageSize, CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (!loadChoices)
            return new ProductSearchResponse([], [], [], 0, effectivePage, effectivePageSize);
        List<Category> categories = context.Categories ?? await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        return new ProductSearchResponse([], ProductEndpoints.BuildCategoryChoices(categories, new CategoryTree(categories)),
            context.Brands!, 0, effectivePage, effectivePageSize);
    }

    private static async Task<IQueryable<Product>> BuildFilteredQueryAsync(CatalogueDbContext db, Guid? categoryId,
        Guid? brandId, string query, List<Category>? categories, CancellationToken cancellationToken)
    {
        IQueryable<Product> products = db.Products.AsNoTracking();
        if (categoryId is Guid selectedCategory)
        {
            Guid[] ids = Descendants(categories!, selectedCategory);
            products = products.Where(product => ids.Contains(product.CategoryId));
        }
        if (brandId is Guid selectedBrand)
            products = products.Where(product => product.PrimaryBrandId == selectedBrand
                || db.ProductAlternativeBrands.Any(link => link.ProductId == product.Id && link.BrandId == selectedBrand));
        if (query.Length != 0)
            products = await ApplyTextFilterAsync(products, db, query, cancellationToken);
        return products;
    }

    private static async Task<(int TotalCount, ProductMatchRow[] Matches)> LoadPagedMatchesAsync(
        IQueryable<Product> products, int effectivePage, int effectivePageSize, CancellationToken cancellationToken)
    {
        int totalCount = await products.CountAsync(cancellationToken);
        int skip = (effectivePage - 1) * effectivePageSize;
        if (totalCount == 0 || skip >= totalCount)
            return (totalCount, []);

        ProductMatchRow[] matches = await products.OrderBy(product => product.Code).ThenBy(product => product.Id)
            .Skip(skip).Take(effectivePageSize)
            .Select(product => new ProductMatchRow(product.Id, product.Code, product.Name, product.CategoryId,
                product.PrimaryBrandId, product.AvailabilityState, product.ExpectedBack, product.Unit))
            .ToArrayAsync(cancellationToken);
        return (totalCount, matches);
    }

    // Fetch today's effective base price in a single batched query for only the paged products.
    private static async Task<Dictionary<Guid, ProductPriceItem>> LoadLatestBasePricesAsync(CatalogueDbContext db,
        ProductMatchRow[] matches, DateOnly today, CancellationToken cancellationToken)
    {
        if (matches.Length == 0) return [];
        Guid[] productIds = [.. matches.Select(match => match.Id)];
        var latestPrices = await db.ProductBasePrices.AsNoTracking()
            .Where(price => productIds.Contains(price.ProductId) && price.EffectiveFrom <= today)
            .GroupBy(price => price.ProductId)
            .Select(group => group.OrderByDescending(price => price.EffectiveFrom)
                .Select(price => new { price.ProductId, price.EffectiveFrom, price.Amount })
                .First())
            .ToArrayAsync(cancellationToken);
        return latestPrices.ToDictionary(
            price => price.ProductId,
            price => new ProductPriceItem(price.EffectiveFrom, price.Amount));
    }

    private static async Task<Dictionary<Guid, ProductReferenceItem>> ResolveBrandsByIdAsync(CatalogueDbContext db,
        ProductReferenceItem[]? brands, ProductMatchRow[] matches, CancellationToken cancellationToken)
    {
        if (brands is not null)
            return brands.ToDictionary(item => item.Id);

        Guid[] primaryBrandIds = [.. matches.Where(match => match.PrimaryBrandId.HasValue)
            .Select(match => match.PrimaryBrandId!.Value).Distinct()];
        return primaryBrandIds.Length == 0
            ? []
            : await db.Brands.AsNoTracking()
                .Where(brand => primaryBrandIds.Contains(brand.Id))
                .Select(brand => new ProductReferenceItem(brand.Id, brand.Name, brand.IsArchived))
                .ToDictionaryAsync(brand => brand.Id, cancellationToken);
    }

    private static async Task<(List<Category>? Categories, CategoryTree? Tree)> LoadCategoriesForOutputAsync(
        bool loadChoices, List<Category>? categories, ProductMatchRow[] matches,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (loadChoices)
            categories ??= await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        else if (categories is null && matches.Length != 0)
            categories = await LoadCategoryAncestorsAsync(db, matches.Select(match => match.CategoryId).Distinct(), cancellationToken);
        return (categories, categories is null ? null : new CategoryTree(categories));
    }

    private static Dictionary<Guid, FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment[]> BuildBreadcrumbs(
        ProductMatchRow[] matches, CategoryTree? tree) =>
        matches.Length == 0
            ? []
            : matches.Select(match => match.CategoryId).Distinct()
                .ToDictionary(id => id, id => tree!.Breadcrumb(id)
                    .Select(part => new FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment(part.Id, part.Name)).ToArray());

    private static ProductSearchItem[] ProjectSearchItems(ProductMatchRow[] matches,
        Dictionary<Guid, FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment[]> breadcrumbs,
        Dictionary<Guid, ProductReferenceItem> byBrand, Dictionary<Guid, ProductPriceItem> pricesByProduct, DateOnly today) =>
        matches.Select(product => new ProductSearchItem(product.Id, product.Code, product.Name,
                breadcrumbs[product.CategoryId],
                // A brand added after the brand list was read has no entry; the product shows without it until the next search.
                product.PrimaryBrandId is Guid primary ? byBrand.GetValueOrDefault(primary) : null,
                ProductAvailabilityText.Label(ProductOrderability.Of(
                    new ProductAvailabilityFacts(product.AvailabilityState, product.ExpectedBack)), today),
                product.Unit, pricesByProduct.GetValueOrDefault(product.Id)))
            .ToArray();

    private static ProductSearchResponse BuildSearchResponse(ProductSearchItem[] items, bool loadChoices,
        List<Category>? categories, CategoryTree? tree, ProductReferenceItem[]? brands,
        int totalCount, int effectivePage, int effectivePageSize)
    {
        ProductCategoryChoice[] categoryChoices = loadChoices ? ProductEndpoints.BuildCategoryChoices(categories!, tree!) : [];
        ProductReferenceItem[] brandChoices = loadChoices ? brands! : [];
        return new ProductSearchResponse(items, categoryChoices, brandChoices, totalCount, effectivePage, effectivePageSize);
    }

    private static async Task<IQueryable<Product>> ApplyTextFilterAsync(
        IQueryable<Product> products, CatalogueDbContext db, string query, CancellationToken cancellationToken)
    {
        // Contains is parameterized and matches literal substrings, including SQL wildcard characters.
        Guid[] matchingBrandIds = await db.Brands.AsNoTracking()
            .Where(brand => brand.Name.Contains(query))
            .Select(brand => brand.Id)
            .ToArrayAsync(cancellationToken);
        Guid[] matchingSupplierIds = await db.Suppliers.AsNoTracking()
            .Where(supplier => supplier.Name.Contains(query))
            .Select(supplier => supplier.Id)
            .ToArrayAsync(cancellationToken);

        Expression<Func<Product, bool>> predicate = product => product.Code.Contains(query)
            || EF.Functions.Collate(product.Name, "Latin1_General_100_CI_AS").Contains(query);
        if (matchingBrandIds.Length != 0)
            predicate = OrElse(predicate, product =>
                (product.PrimaryBrandId != null && matchingBrandIds.Contains(product.PrimaryBrandId.Value))
                || db.ProductAlternativeBrands.Any(link => link.ProductId == product.Id && matchingBrandIds.Contains(link.BrandId)));
        if (matchingSupplierIds.Length != 0)
            predicate = OrElse(predicate, product =>
                product.SupplierId != null && matchingSupplierIds.Contains(product.SupplierId.Value));

        return products.Where(predicate);
    }

    private static Expression<Func<Product, bool>> OrElse(
        Expression<Func<Product, bool>> left, Expression<Func<Product, bool>> right)
    {
        ParameterExpression parameter = left.Parameters[0];
        Expression reboundRight = new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<Product, bool>>(Expression.OrElse(left.Body, reboundRight), parameter);
    }

    private static async Task<List<Category>> LoadCategoryAncestorsAsync(
        CatalogueDbContext db, IEnumerable<Guid> categoryIds, CancellationToken cancellationToken)
    {
        Dictionary<Guid, Category> loaded = [];
        HashSet<Guid> frontier = [.. categoryIds];
        while (frontier.Count != 0)
        {
            Guid[] batch = [.. frontier];
            frontier.Clear();
            List<Category> rows = await db.Categories.AsNoTracking()
                .Where(category => batch.Contains(category.Id))
                .ToListAsync(cancellationToken);
            foreach (Category row in rows)
            {
                if (loaded.TryAdd(row.Id, row) && row.ParentId is Guid parentId && !loaded.ContainsKey(parentId))
                    frontier.Add(parentId);
            }
        }
        return [.. loaded.Values];
    }

    private static Guid[] Descendants(IReadOnlyList<Category> categories, Guid root)
    {
        var children = categories.Where(category => category.ParentId != null)
            .GroupBy(category => category.ParentId!.Value).ToDictionary(group => group.Key, group => group.Select(c => c.Id).ToArray());
        HashSet<Guid> visited = [];
        Stack<Guid> pending = new([root]);
        while (pending.TryPop(out Guid id))
        {
            if (!visited.Add(id)) continue;
            foreach (Guid child in children.GetValueOrDefault(id) ?? []) pending.Push(child);
        }
        return visited.ToArray();
    }

    private sealed record SearchContext(ProductReferenceItem[]? Brands, List<Category>? Categories);

    private sealed record ProductMatchRow(Guid Id, string Code, string Name, Guid CategoryId, Guid? PrimaryBrandId,
        ProductAvailabilityState AvailabilityState, DateOnly? ExpectedBack, string Unit);

    private sealed class ParameterReplacer(ParameterExpression source, ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == source ? target : base.VisitParameter(node);
    }
}
