using System.Data;
using System.Globalization;
using System.Security.Claims;
using FieldSales.Pricing;
using FieldSales.Quantities;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

public sealed record CreateProductRequest(string? Code, string? Name, Guid? CategoryId,
    string? Unit, decimal? BasePrice, decimal? QuantityStep = null, decimal? MinimumQuantity = null);
public sealed record SetProductUnitRequest(string? Unit, decimal? QuantityStep, decimal? MinimumQuantity);
public sealed record AddProductBasePriceRequest(decimal? BasePrice, DateOnly? EffectiveFrom);

public static class ProductEndpoints
{
    private const string ProductChanged = "This product changed while you were saving. Reload it and try again.";
    private const string BreaksChanged = "These breaks changed while you were saving. Reload them and try again.";

    public static void MapProductEndpoints(this WebApplication app)
    {
        RouteGroupBuilder products = app.MapGroup("/catalogue/products")
            .RequireAuthorization("HeadOfficeCatalogue");

        products.MapGet("/category-choices", GetCategoryChoicesAsync);
        products.MapGet("/{id:guid}", GetByIdAsync);
        products.MapGet("/search", ProductSearchQuery.SearchAsync);
        products.MapPost("/", CreateAsync);
        products.MapGet("/{id:guid}/order-units", ProductOrderUnits.ReadAsync);
        products.MapPut("/{id:guid}/unit", SetUnitAsync);
        products.MapPost("/{id:guid}/base-prices", AddBasePriceAsync);
        products.MapPut("/{id:guid}/quantity-breaks", SetQuantityBreaksAsync);
        products.MapPut("/{id:guid}/classification", SetClassificationAsync);
        products.MapPost("/{id:guid}/attributes", AddAttributeAsync);
        products.MapPut("/{id:guid}/availability", ProductAvailabilityEndpoint.SetAsync);
        products.MapGet("/{id:guid}/retirement-impact", (Guid id, ProductRetirement retirement, ClaimsPrincipal user, CancellationToken ct) =>
            retirement.PreviewAsync(id, user, ct));
        products.MapPost("/{id:guid}/retirement", (Guid id, ConfirmRetirementRequest request, ProductRetirement retirement,
            ClaimsPrincipal user, CancellationToken ct) => retirement.ConfirmAsync(id, request, user, ct));
    }

    private static async Task<IResult> GetCategoryChoicesAsync(CatalogueDbContext db, CancellationToken cancellationToken)
    {
        List<Category> all = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        CategoryTree tree = new(all);
        return Results.Ok(all.Select(category => new ProductCategoryChoice(category.Id, tree.Path(category.Id)))
            .OrderBy(choice => choice.Path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static async Task<IResult> GetByIdAsync(Guid id, CatalogueDbContext db, TimeProvider clock, HttpContext http,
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
        DateOnly today = Today(clock);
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
        return new ProductDetails(ToItem(product),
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

    private static Task<IResult> SetClassificationAsync(Guid id, SetProductClassificationRequest request,
        ProductReferenceAssignments assignments, CancellationToken cancellationToken) =>
        RunReferenceSaveAsync(async () =>
        {
            var result = await assignments.SaveClassificationAsync(id, request, cancellationToken);
            return result.Status switch
            {
                ProductClassificationSaveStatus.Missing => Results.NotFound(),
                ProductClassificationSaveStatus.Invalid => Results.ValidationProblem(result.Errors!.ToDictionary(pair => pair.Key, pair => pair.Value)),
                _ => Results.NoContent()
            };
        });

    // A duplicate attribute row means another save took the same position first.
    private static Task<IResult> AddAttributeAsync(Guid id, AddProductAttributeRequest request,
        ProductReferenceAssignments assignments, CancellationToken cancellationToken) =>
        RunReferenceSaveAsync(async () =>
        {
            var result = await assignments.SaveAttributeAsync(id, request, cancellationToken);
            return result.Status switch
            {
                ProductAttributeSaveStatus.Missing => Results.NotFound(),
                ProductAttributeSaveStatus.Invalid => Results.ValidationProblem(result.Errors!.ToDictionary(pair => pair.Key, pair => pair.Value)),
                _ => Results.NoContent()
            };
        }, catchUniqueViolation: true);

    private static async Task<IResult> RunReferenceSaveAsync(Func<Task<IResult>> save, bool catchUniqueViolation = false)
    {
        try
        {
            return await save();
        }
        catch (DbUpdateConcurrencyException)
        {
            return ReferenceConflict();
        }
        catch (Exception exception) when (SqlServerErrors.IsReferenceOrDeadlockConflict(exception)
            || catchUniqueViolation && SqlServerErrors.IsUniqueViolation(exception))
        {
            return ReferenceConflict();
        }
    }

    private static IResult ReferenceConflict() => Results.Conflict(new ProductSaveError(string.Empty,
        "The product or a selected reference changed. Reload the record before continuing."));

    private static async Task<IResult> CreateAsync(CreateProductRequest request, CatalogueDbContext db,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        (Dictionary<string, string[]> errors, QuantityRules? rules) = await ValidateCreateAsync(request, db, cancellationToken);
        if (errors.Count != 0) return Results.ValidationProblem(errors);

        string code = request.Code!.Trim();
        Product? existing = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(product => product.Code == code, cancellationToken);
        if (existing is not null) return Duplicate(existing);

        Product added = Product.Create(code, request.Name!, request.CategoryId!.Value,
            request.BasePrice!.Value, Today(clock), rules!);
        db.Products.Add(added);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlServerErrors.IsUniqueViolation(exception))
        {
            // The unique index settles concurrent saves; report the persisted winner's code and name.
            existing = await db.Products.AsNoTracking()
                .SingleAsync(product => product.Code == code, cancellationToken);
            return Duplicate(existing);
        }
        return Results.Created($"/catalogue/products/{added.Id}", ToItem(added));
    }

    private static async Task<(Dictionary<string, string[]> Errors, QuantityRules? Rules)> ValidateCreateAsync(
        CreateProductRequest request, CatalogueDbContext db, CancellationToken cancellationToken)
    {
        Dictionary<string, string[]> errors = [];
        if (!NameRules.IsValid(request.Code, Product.MaximumCodeLength))
            errors["Code"] = ["Enter a product code of up to 100 characters."];
        if (!NameRules.IsValid(request.Name, Product.MaximumNameLength))
            errors["Name"] = ["Enter a product name of up to 200 characters."];
        if (request.CategoryId is null || request.CategoryId == Guid.Empty
            || !await db.Categories.AnyAsync(category => category.Id == request.CategoryId, cancellationToken))
            errors["CategoryId"] = ["Choose a category"];
        QuantityRules.TryCreate(request.Unit, request.QuantityStep, request.MinimumQuantity,
            out QuantityRules? rules, out var quantityErrors);
        foreach (var error in quantityErrors) errors[error.Key] = error.Value;
        if (request.BasePrice is null) errors["BasePrice"] = ["Enter a base price."];
        else if (!ProductBasePrice.IsValidAmount(request.BasePrice.Value))
            errors["BasePrice"] = [ProductBasePrice.InvalidAmountMessage];
        return (errors, rules);
    }

    private static async Task<IResult> SetUnitAsync(Guid id, SetProductUnitRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (!QuantityRules.TryCreate(request.Unit, request.QuantityStep, request.MinimumQuantity, out var accepted, out var errors))
            return await ProductExistsAsync(db, id, cancellationToken)
                ? Results.ValidationProblem(errors.ToDictionary(error => error.Key, error => error.Value))
                : Results.NotFound();
        QuantityRules rules = accepted;
        try
        {
            // Serializable, so a break saved meanwhile can't slip past the misfit check.
            return await CatalogueTransactions.RunAsync<IResult>(db, IsolationLevel.Serializable, async transaction =>
            {
                Product? product = await db.Products.Include(product => product.QuantityBreaks)
                    .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
                if (product is null) return Results.NotFound();
                // WI-062 D5: a break the new rules wouldn't allow must be changed or removed first.
                if (product.BreaksMisfit(rules) is { } misfit)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["Unit"] = [misfit] });
                // Orders already taken keep their own unit (WI-068); head office is shown how many before saving.
                product.SetQuantityRules(rules);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(ToItem(product));
            }, cancellationToken);
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException
            || SqlServerErrors.IsReferenceOrDeadlockConflict(exception))
        {
            return Results.Conflict(new ProductSaveError(string.Empty, ProductChanged));
        }
    }

    private static async Task<IResult> AddBasePriceAsync(Guid id, AddProductBasePriceRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (!await ProductExistsAsync(db, id, cancellationToken)) return Results.NotFound();

        Dictionary<string, string[]> errors = [];
        if (request.BasePrice is null) errors["BasePrice"] = ["Enter a base price."];
        else if (!ProductBasePrice.IsValidAmount(request.BasePrice.Value))
            errors["BasePrice"] = [ProductBasePrice.InvalidAmountMessage];
        if (request.EffectiveFrom is null) errors["EffectiveFrom"] = ["Enter an effective from date."];
        if (errors.Count != 0) return Results.ValidationProblem(errors);

        DateOnly effectiveFrom = request.EffectiveFrom!.Value;
        if (await HasPriceOnAsync(db, id, effectiveFrom, cancellationToken)) return DuplicatePrice(effectiveFrom);
        db.ProductBasePrices.Add(ProductBasePrice.Create(id, request.BasePrice!.Value, effectiveFrom));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlServerErrors.IsUniqueViolation(exception))
        {
            // A competing insert may have won after the check.
            if (!await HasPriceOnAsync(db, id, effectiveFrom, cancellationToken)) throw;
            return DuplicatePrice(effectiveFrom);
        }
        return Results.Created($"/catalogue/products/{id}",
            new ProductPriceItem(effectiveFrom, request.BasePrice.Value));
    }

    private static Task<bool> HasPriceOnAsync(CatalogueDbContext db, Guid id, DateOnly effectiveFrom,
        CancellationToken cancellationToken) => db.ProductBasePrices.AsNoTracking()
        .AnyAsync(price => price.ProductId == id && price.EffectiveFrom == effectiveFrom, cancellationToken);

    // WI-062 D2: the whole set at once, replacing the product's breaks; D3's rules, field by field.
    private static async Task<IResult> SetQuantityBreaksAsync(Guid id, SetProductQuantityBreaksRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (request.Breaks is null)
            return await ProductExistsAsync(db, id, cancellationToken)
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["Breaks"] = ["Send the product's breaks."] })
                : Results.NotFound();
        QuantityBreakInput[] breaks = [.. request.Breaks.Select(entry => new QuantityBreakInput(entry?.FromQuantity, entry?.Price))];
        try
        {
            // Serializable, so a unit change saved meanwhile can't leave breaks the new unit doesn't allow.
            return await CatalogueTransactions.RunAsync<IResult>(db, IsolationLevel.Serializable, async transaction =>
            {
                Product? product = await db.Products.Include(product => product.QuantityBreaks)
                    .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
                if (product is null) return Results.NotFound();
                if (QuantityBreakRules.Validate(product.GetQuantityRules(), breaks) is { Count: > 0 } errors)
                    return Results.ValidationProblem(errors);
                product.SetQuantityBreaks(breaks);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.NoContent();
            }, cancellationToken);
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException || SqlServerErrors.IsUniqueViolation(exception)
            || SqlServerErrors.IsReferenceOrDeadlockConflict(exception))
        {
            // Another save of this product's breaks landed first.
            return Results.Conflict(new ProductSaveError(string.Empty, BreaksChanged));
        }
    }

    private static Task<bool> ProductExistsAsync(CatalogueDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Products.AsNoTracking().AnyAsync(product => product.Id == id, cancellationToken);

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

    private static IResult DuplicatePrice(DateOnly effectiveFrom) => Results.Conflict(
        new ProductSaveError("EffectiveFrom",
            $"A price already starts on {effectiveFrom.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} — edit it instead"));

    private static IResult Duplicate(Product product) => Results.Conflict(new ProductSaveError("Code",
        $"Code {product.Code} is already used by {product.Name}"));

    private static ProductItem ToItem(Product product) =>
        new(product.Id, product.Code, product.Name, product.CategoryId, product.Unit,
            product.QuantityStep, product.MinimumQuantity);

    /// <summary>The business day (Europe/Dublin), shared with the tablet (WI-059 D1).</summary>
    internal static DateOnly Today(TimeProvider clock) => BusinessCalendar.Today(clock.GetUtcNow());
}
