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
        int effectivePageSize = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaximumPageSize);
        int effectivePage = Math.Clamp(page ?? 1, 1, int.MaxValue / effectivePageSize);
        bool loadChoices = includeChoices ?? true;

        ProductReferenceItem[]? brands = loadChoices
            ? await db.Brands.AsNoTracking().OrderBy(brand => brand.Name).ThenBy(brand => brand.Id)
                .Select(brand => new ProductReferenceItem(brand.Id, brand.Name, brand.IsArchived)).ToArrayAsync(cancellationToken)
            : null;
        // The category filter needs the tree first; otherwise it is read after the products, so a category added meanwhile is in it.
        List<Category>? categories = categoryId is null ? null : await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        if (categoryId is Guid category && !categories!.Any(item => item.Id == category))
            return Results.NotFound();
        if (brandId is Guid brand)
        {
            bool brandExists = brands is not null
                ? brands.Any(item => item.Id == brand)
                : await db.Brands.AsNoTracking().AnyAsync(item => item.Id == brand, cancellationToken);
            if (!brandExists) return Results.NotFound();
        }

        string query = q?.Trim() ?? string.Empty;
        if (query.Length > LongestMatchableQuery)
        {
            if (!loadChoices)
                return Results.Ok(new ProductSearchResponse([], [], [], 0, effectivePage, effectivePageSize));
            categories ??= await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
            return Results.Ok(new ProductSearchResponse([], Choices(categories, new CategoryTree(categories)), brands!,
                0, effectivePage, effectivePageSize));
        }

        IQueryable<Product> products = db.Products.AsNoTracking();
        if (categoryId is Guid selectedCategory)
        {
            var ids = Descendants(categories!, selectedCategory);
            products = products.Where(product => ids.Contains(product.CategoryId));
        }
        if (brandId is Guid selectedBrand)
            products = products.Where(product => product.PrimaryBrandId == selectedBrand
                || db.ProductAlternativeBrands.Any(link => link.ProductId == product.Id && link.BrandId == selectedBrand));
        if (query.Length != 0)
        {
            products = await ApplyTextFilterAsync(products, db, query, cancellationToken);
        }

        int totalCount = await products.CountAsync(cancellationToken);
        int skip = (effectivePage - 1) * effectivePageSize;
        var matches = totalCount == 0 || skip >= totalCount
            ? []
            : await products.OrderBy(product => product.Code).ThenBy(product => product.Id)
                .Skip(skip).Take(effectivePageSize)
                .Select(product => new
                {
                    product.Id, product.Code, product.Name, product.CategoryId, product.PrimaryBrandId,
                    product.AvailabilityState, product.ExpectedBack, product.Unit
                })
                .ToArrayAsync(cancellationToken);

        DateOnly today = ProductEndpoints.Today(clock);
        // Fetch today's effective base price in a single batched query for only the paged products.
        Dictionary<Guid, ProductPriceItem> pricesByProduct = [];
        if (matches.Length != 0)
        {
            Guid[] productIds = [.. matches.Select(match => match.Id)];
            var latestPrices = await db.ProductBasePrices.AsNoTracking()
                .Where(price => productIds.Contains(price.ProductId) && price.EffectiveFrom <= today)
                .GroupBy(price => price.ProductId)
                .Select(group => group.OrderByDescending(price => price.EffectiveFrom)
                    .Select(price => new { price.ProductId, price.EffectiveFrom, price.Amount })
                    .First())
                .ToArrayAsync(cancellationToken);
            pricesByProduct = latestPrices.ToDictionary(
                price => price.ProductId,
                price => new ProductPriceItem(price.EffectiveFrom, price.Amount));
        }

        Dictionary<Guid, ProductReferenceItem> byBrand;
        if (brands is not null)
        {
            byBrand = brands.ToDictionary(item => item.Id);
        }
        else
        {
            Guid[] primaryBrandIds = [.. matches.Where(match => match.PrimaryBrandId.HasValue)
                .Select(match => match.PrimaryBrandId!.Value).Distinct()];
            byBrand = primaryBrandIds.Length == 0
                ? []
                : await db.Brands.AsNoTracking()
                    .Where(brand => primaryBrandIds.Contains(brand.Id))
                    .Select(brand => new ProductReferenceItem(brand.Id, brand.Name, brand.IsArchived))
                    .ToDictionaryAsync(brand => brand.Id, cancellationToken);
        }

        if (loadChoices)
            categories ??= await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        else if (categories is null && matches.Length != 0)
            categories = await LoadCategoryAncestorsAsync(db, matches.Select(match => match.CategoryId).Distinct(), cancellationToken);

        CategoryTree? tree = categories is null ? null : new CategoryTree(categories);
        Dictionary<Guid, FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment[]> breadcrumbs = matches.Length == 0
            ? []
            : matches.Select(match => match.CategoryId).Distinct()
                .ToDictionary(id => id, id => tree!.Breadcrumb(id)
                    .Select(part => new FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment(part.Id, part.Name)).ToArray());

        var items = matches.Select(product => new ProductSearchItem(product.Id, product.Code, product.Name,
                breadcrumbs[product.CategoryId],
                // A brand added after the brand list was read has no entry; the product shows without it until the next search.
                product.PrimaryBrandId is Guid primary ? byBrand.GetValueOrDefault(primary) : null,
                ProductAvailabilityText.Label(ProductOrderability.Of(
                    new ProductAvailabilityFacts(product.AvailabilityState, product.ExpectedBack)), today),
                product.Unit, pricesByProduct.GetValueOrDefault(product.Id)))
            .ToArray();

        ProductCategoryChoice[] categoryChoices = loadChoices ? Choices(categories!, tree!) : [];
        ProductReferenceItem[] brandChoices = loadChoices ? brands! : [];
        return Results.Ok(new ProductSearchResponse(items, categoryChoices, brandChoices,
            totalCount, effectivePage, effectivePageSize));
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

        return (matchingBrandIds.Length != 0, matchingSupplierIds.Length != 0) switch
        {
            (false, false) => products.Where(product => product.Code.Contains(query)
                || EF.Functions.Collate(product.Name, "Latin1_General_100_CI_AS").Contains(query)),
            (true, false) => products.Where(product => product.Code.Contains(query)
                || EF.Functions.Collate(product.Name, "Latin1_General_100_CI_AS").Contains(query)
                || (product.PrimaryBrandId != null && matchingBrandIds.Contains(product.PrimaryBrandId.Value))
                || db.ProductAlternativeBrands.Any(link => link.ProductId == product.Id && matchingBrandIds.Contains(link.BrandId))),
            (false, true) => products.Where(product => product.Code.Contains(query)
                || EF.Functions.Collate(product.Name, "Latin1_General_100_CI_AS").Contains(query)
                || (product.SupplierId != null && matchingSupplierIds.Contains(product.SupplierId.Value))),
            (true, true) => products.Where(product => product.Code.Contains(query)
                || EF.Functions.Collate(product.Name, "Latin1_General_100_CI_AS").Contains(query)
                || (product.PrimaryBrandId != null && matchingBrandIds.Contains(product.PrimaryBrandId.Value))
                || db.ProductAlternativeBrands.Any(link => link.ProductId == product.Id && matchingBrandIds.Contains(link.BrandId))
                || (product.SupplierId != null && matchingSupplierIds.Contains(product.SupplierId.Value)))
        };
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

    private static ProductCategoryChoice[] Choices(IReadOnlyList<Category> categories, CategoryTree tree) =>
        categories.Select(category => new ProductCategoryChoice(category.Id, tree.Path(category.Id)))
            .OrderBy(choice => choice.Path, StringComparer.OrdinalIgnoreCase).ThenBy(choice => choice.Id).ToArray();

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
}
