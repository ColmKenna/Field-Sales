using FieldSales.Catalogue.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

public static class ProductSearchQuery
{
    // Longer than any code, product, brand or supplier name, so nothing could match.
    private const int LongestMatchableQuery = 400;

    public static async Task<IResult> SearchAsync(string? q, Guid? categoryId, Guid? brandId,
        CatalogueDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var brands = await db.Brands.AsNoTracking().OrderBy(brand => brand.Name).ThenBy(brand => brand.Id)
            .Select(brand => new ProductReferenceItem(brand.Id, brand.Name, brand.IsArchived)).ToArrayAsync(cancellationToken);
        // The category filter needs the tree first; otherwise it is read after the products, so a category added meanwhile is in it.
        List<Category>? categories = categoryId is null ? null : await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        if (categoryId is Guid category && !categories!.Any(item => item.Id == category)
            || brandId is Guid brand && !brands.Any(item => item.Id == brand)) return Results.NotFound();

        string query = q?.Trim() ?? string.Empty;
        if (query.Length > LongestMatchableQuery)
        {
            categories ??= await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
            return Results.Ok(new ProductSearchResponse([], Choices(categories, new CategoryTree(categories)), brands));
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
            // Contains is parameterized and matches literal substrings, including SQL wildcard characters.
            products = products.Where(product => product.Code.Contains(query)
                || EF.Functions.Collate(product.Name, "Latin1_General_100_CI_AS").Contains(query)
                || db.Brands.Any(brand => brand.Id == product.PrimaryBrandId && brand.Name.Contains(query))
                || db.ProductAlternativeBrands.Any(link => link.ProductId == product.Id
                    && db.Brands.Any(brand => brand.Id == link.BrandId && brand.Name.Contains(query)))
                || db.Suppliers.Any(supplier => supplier.Id == product.SupplierId && supplier.Name.Contains(query)));
        }
        DateOnly today = ProductEndpoints.Today(clock);
        // Only today's price per product comes back, not its whole history.
        var matches = await products.OrderBy(product => product.Code).ThenBy(product => product.Id)
            .Select(product => new
            {
                product.Id, product.Code, product.Name, product.CategoryId, product.PrimaryBrandId,
                product.AvailabilityState, product.ExpectedBack, product.Unit,
                Price = product.BasePrices.Where(price => price.EffectiveFrom <= today)
                    .OrderByDescending(price => price.EffectiveFrom)
                    .Select(price => new { price.EffectiveFrom, price.Amount })
                    .FirstOrDefault()
            })
            .ToArrayAsync(cancellationToken);
        categories ??= await db.Categories.AsNoTracking().ToListAsync(cancellationToken);

        var tree = new CategoryTree(categories);
        var byBrand = brands.ToDictionary(item => item.Id);
        Dictionary<Guid, FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment[]> breadcrumbs = matches
            .Select(match => match.CategoryId).Distinct()
            .ToDictionary(id => id, id => tree.Breadcrumb(id)
                .Select(part => new FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment(part.Id, part.Name)).ToArray());
        var items = matches.Select(product => new ProductSearchItem(product.Id, product.Code, product.Name,
                breadcrumbs[product.CategoryId],
                // A brand added after the brand list was read has no entry; the product shows without it until the next search.
                product.PrimaryBrandId is Guid primary ? byBrand.GetValueOrDefault(primary) : null,
                ProductAvailabilityText.Label(ProductOrderability.Of(
                    new ProductAvailabilityFacts(product.AvailabilityState, product.ExpectedBack)), today),
                product.Unit, product.Price is null ? null : new ProductPriceItem(product.Price.EffectiveFrom, product.Price.Amount)))
            .ToArray();
        return Results.Ok(new ProductSearchResponse(items, Choices(categories, tree), brands));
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
