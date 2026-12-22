using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

internal static class ProductReadEndpoints
{
    internal static async Task<IResult> GetCategoryChoicesAsync(CatalogueDbContext db, CancellationToken cancellationToken)
    {
        List<Category> all = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        return Results.Ok(ProductEndpoints.BuildCategoryChoices(all, new CategoryTree(all)));
    }

    internal static async Task<IResult> GetByIdAsync(Guid id, CatalogueDbContext db, TimeProvider clock, HttpContext http,
        IStaffDirectory staff, ILogger<ProductDetails> logger, CancellationToken cancellationToken)
    {
        Product? product = await db.Products.AsNoTracking().Include(product => product.BasePrices)
            .Include(product => product.QuantityBreaks)
            .Include(product => product.AttributeValues).ThenInclude(value => value.AttributeName)
            .Include(product => product.AlternativeBrands)
            .AsSplitQuery()
            .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
        if (product is null) return Results.NotFound();

        List<Category> categories = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        DateOnly today = ProductEndpoints.Today(clock);
        (ProductClassificationChoices activeChoices, ProductReferenceItem[] activeAttributeNames) =
            await LoadActiveReferenceChoicesAsync(db, cancellationToken);
        (ProductReferenceItem? profile, ProductReferenceItem? supplier, ProductReferenceItem? restrictionGroup, ProductBrandItem[] brands) =
            await ResolveProductReferencesAsync(product, activeChoices, db, cancellationToken);
        ProductAvailabilityItem availability =
            await ProductAvailabilityEndpoint.ReadAsync(product, today, http, staff, logger, cancellationToken);

        return Results.Ok(BuildProductDetails(product, categories, today, activeChoices, activeAttributeNames,
            profile, supplier, restrictionGroup, brands, availability));
    }

    // The active choices also resolve the product's own references; only archived ones need a further read.
    private static async Task<(ProductClassificationChoices Choices, ProductReferenceItem[] AttributeNames)>
        LoadActiveReferenceChoicesAsync(CatalogueDbContext db, CancellationToken cancellationToken)
    {
        ProductReferenceItem[] activeProfiles = await ActiveChoicesAsync(db.ProductProfiles, cancellationToken);
        ProductReferenceItem[] activeBrands = await ActiveChoicesAsync(db.Brands, cancellationToken);
        ProductReferenceItem[] activeSuppliers = await ActiveChoicesAsync(db.Suppliers, cancellationToken);
        ProductReferenceItem[] activeRestrictionGroups = await ActiveChoicesAsync(db.RestrictionGroups, cancellationToken);
        ProductReferenceItem[] activeAttributeNames = await ActiveChoicesAsync(db.AttributeNames, cancellationToken);
        return (new ProductClassificationChoices(activeProfiles, activeBrands, activeSuppliers, activeRestrictionGroups),
            activeAttributeNames);
    }

    private static async Task<(ProductReferenceItem? Profile, ProductReferenceItem? Supplier,
        ProductReferenceItem? RestrictionGroup, ProductBrandItem[] Brands)> ResolveProductReferencesAsync(
        Product product, ProductClassificationChoices active, CatalogueDbContext db, CancellationToken cancellationToken)
    {
        ProductReferenceItem? profile = await ResolveReferenceAsync(product.ProductProfileId, active.Profiles,
            db.ProductProfiles, cancellationToken);
        ProductReferenceItem? supplier = await ResolveReferenceAsync(product.SupplierId, active.Suppliers,
            db.Suppliers, cancellationToken);
        ProductReferenceItem? restrictionGroup = await ResolveReferenceAsync(product.RestrictionGroupId,
            active.RestrictionGroups, db.RestrictionGroups, cancellationToken);
        ProductBrandItem[] brands = await ResolveBrandsAsync(product, active.Brands, db, cancellationToken);
        return (profile, supplier, restrictionGroup, brands);
    }

    private static ProductDetails BuildProductDetails(Product product, List<Category> categories, DateOnly today,
        ProductClassificationChoices activeChoices, ProductReferenceItem[] activeAttributeNames,
        ProductReferenceItem? profile, ProductReferenceItem? supplier, ProductReferenceItem? restrictionGroup,
        ProductBrandItem[] brands, ProductAvailabilityItem availability)
    {
        ProductBasePrice? price = product.BasePriceOn(today);
        return new ProductDetails(ProductEndpoints.ToItem(product),
            new CategoryTree(categories).Breadcrumb(product.CategoryId)
                .Select(segment => new FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment(segment.Id, segment.Name)).ToArray(),
            price is null ? null : new ProductPriceItem(price.EffectiveFrom, price.Amount),
            product.BasePrices.OrderByDescending(entry => entry.EffectiveFrom)
                .Select(entry => new ProductPriceItem(entry.EffectiveFrom, entry.Amount)).ToArray(),
            product.Attributes.Select(attribute =>
                new FieldSales.Catalogue.Contracts.ProductAttribute(attribute.Name, attribute.Value, attribute.IsArchived)).ToArray(),
            brands, profile, supplier, restrictionGroup,
            activeChoices,
            activeAttributeNames,
            QuantityBreakItems(product, price?.Amount),
            availability);
    }

    private static Task<ProductReferenceItem[]> ActiveChoicesAsync<T>(IQueryable<T> items,
        CancellationToken cancellationToken) where T : NamedReferenceItem => items.AsNoTracking()
        .Where(item => !item.IsArchived).OrderBy(item => item.Name)
        .Select(item => new ProductReferenceItem(item.Id, item.Name, item.IsArchived)).ToArrayAsync(cancellationToken);

    private static async Task<ProductReferenceItem?> ResolveReferenceAsync<T>(Guid? id,
        IReadOnlyList<ProductReferenceItem> activeChoices, IQueryable<T> items, CancellationToken cancellationToken)
        where T : NamedReferenceItem
    {
        if (id is not Guid targetId) return null;
        if (activeChoices.FirstOrDefault(item => item.Id == targetId) is { } active) return active;
        return await items.AsNoTracking().Where(item => item.Id == targetId)
            .Select(item => new ProductReferenceItem(item.Id, item.Name, item.IsArchived))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>The product's primary and alternative brands by name, each once with its roles; archived ones are read separately.</summary>
    private static async Task<ProductBrandItem[]> ResolveBrandsAsync(Product product, IReadOnlyList<ProductReferenceItem> activeBrands,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        HashSet<Guid> alternativeIds = product.AlternativeBrands.Select(link => link.BrandId).ToHashSet();
        HashSet<Guid> ids = [.. alternativeIds];
        if (product.PrimaryBrandId is Guid primaryId) ids.Add(primaryId);
        Dictionary<Guid, ProductReferenceItem> found = activeBrands.Where(brand => ids.Contains(brand.Id))
            .ToDictionary(brand => brand.Id);
        Guid[] missingIds = ids.Where(brandId => !found.ContainsKey(brandId)).ToArray();
        if (missingIds.Length != 0)
            foreach (ProductReferenceItem archived in await db.Brands.AsNoTracking().Where(brand => missingIds.Contains(brand.Id))
                         .Select(brand => new ProductReferenceItem(brand.Id, brand.Name, brand.IsArchived)).ToArrayAsync(cancellationToken))
                found[archived.Id] = archived;
        return found.Values.OrderBy(brand => brand.Name, StringComparer.OrdinalIgnoreCase).ThenBy(brand => brand.Id)
            .Select(brand => new ProductBrandItem(brand.Id, brand.Name, brand.IsArchived, brand.Id == product.PrimaryBrandId,
                alternativeIds.Contains(brand.Id)))
            .ToArray();
    }

    /// <summary>The product's breaks by quantity, each flagged when it will never apply (WI-062 D4). Breaks come in quantity order, so a
    /// break is above a cheaper one exactly when an earlier break is cheaper.</summary>
    private static ProductQuantityBreakItem[] QuantityBreakItems(Product product, decimal? basePriceToday)
    {
        IReadOnlyList<ProductQuantityBreak> breaks = product.QuantityBreaks;
        ProductQuantityBreakItem[] items = new ProductQuantityBreakItem[breaks.Count];
        decimal? lowestPrice = null;
        for (int index = 0; index < breaks.Count; index++)
        {
            ProductQuantityBreak entry = breaks[index];
            bool aboveCheaper = lowestPrice is decimal lowest && entry.Price > lowest;
            if (lowestPrice is null || entry.Price < lowestPrice.Value) lowestPrice = entry.Price;
            items[index] = new ProductQuantityBreakItem(entry.FromQuantity, entry.Price, aboveCheaper, entry.IsAboveBase(basePriceToday));
        }
        return items;
    }
}
