using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using FieldSales.Pricing;
using FieldSales.Quantities;
using System.Globalization;

namespace FieldSales.Api.Catalogue;

public sealed record CreateProductRequest(string? Code, string? Name, Guid? CategoryId,
    string? Unit, decimal? BasePrice, decimal? QuantityStep = null, decimal? MinimumQuantity = null);
public sealed record SetProductUnitRequest(string? Unit, decimal? QuantityStep, decimal? MinimumQuantity);
public sealed record AddProductBasePriceRequest(decimal? BasePrice, DateOnly? EffectiveFrom);

public static class ProductEndpoints
{
    public static void MapProductEndpoints(this WebApplication app)
    {
        RouteGroupBuilder products = app.MapGroup("/catalogue/products")
            .RequireAuthorization("HeadOfficeCatalogue");

        products.MapGet("/category-choices", async (CatalogueDbContext db, CancellationToken cancellationToken) =>
        {
            List<Category> all = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
            CategoryTree tree = new(all);
            return Results.Ok(all.Select(category => new ProductCategoryChoice(category.Id,
                    tree.Path(category.Id)))
                .OrderBy(choice => choice.Path).ToArray());
        });

        products.MapGet("/{id:guid}", async (Guid id, CatalogueDbContext db,
            TimeProvider clock, HttpContext http, FieldSales.StaffAccess.IStaffDirectory staff, ILogger<ProductDetails> logger,
            CancellationToken cancellationToken) =>
        {
            Product? product = await db.Products.AsNoTracking().Include(product => product.BasePrices)
                .Include(product => product.QuantityBreaks)
                .Include(product => product.AttributeValues).ThenInclude(value => value.AttributeName)
                .AsSplitQuery()
                .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
            if (product is null) return Results.NotFound();
            List<Category> categories = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
            DateOnly today = Today(clock);
            ProductBasePrice? price = product.BasePriceOn(today);
            var brands = await db.Brands.AsNoTracking().Where(brand => brand.Id == product.PrimaryBrandId
                || db.ProductAlternativeBrands.Any(link => link.ProductId == id && link.BrandId == brand.Id))
                .OrderBy(brand => brand.Name).Select(brand => new ProductBrandItem(brand.Id, brand.Name,
                    brand.IsArchived, brand.Id == product.PrimaryBrandId,
                    db.ProductAlternativeBrands.Any(link => link.ProductId == id && link.BrandId == brand.Id))).ToArrayAsync(cancellationToken);
            var profile = await db.ProductProfiles.AsNoTracking().Where(item => item.Id == product.ProductProfileId)
                .Select(item => new ProductReferenceItem(item.Id, item.Name, item.IsArchived)).SingleOrDefaultAsync(cancellationToken);
            var supplier = await db.Suppliers.AsNoTracking().Where(item => item.Id == product.SupplierId)
                .Select(item => new ProductReferenceItem(item.Id, item.Name, item.IsArchived)).SingleOrDefaultAsync(cancellationToken);
            var restrictionGroup = await db.RestrictionGroups.AsNoTracking().Where(item => item.Id == product.RestrictionGroupId)
                .Select(item => new ProductReferenceItem(item.Id, item.Name, item.IsArchived)).SingleOrDefaultAsync(cancellationToken);
            return Results.Ok(new ProductDetails(ToItem(product),
                new CategoryTree(categories).Breadcrumb(product.CategoryId)
                    .Select(segment => new FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment(segment.Id, segment.Name)).ToArray(),
                price is null ? null : new ProductPriceItem(price.EffectiveFrom, price.Amount),
                product.BasePrices.OrderByDescending(entry => entry.EffectiveFrom)
                    .Select(entry => new ProductPriceItem(entry.EffectiveFrom, entry.Amount)).ToArray(),
                product.Attributes.Select(attribute => new FieldSales.Catalogue.Contracts.ProductAttribute(attribute.Name, attribute.Value, attribute.IsArchived)).ToArray(),
                brands, profile, supplier, restrictionGroup, new ProductClassificationChoices(
                    await ActiveChoicesAsync(db.ProductProfiles, cancellationToken),
                    await ActiveChoicesAsync(db.Brands, cancellationToken),
                    await ActiveChoicesAsync(db.Suppliers, cancellationToken),
                    await ActiveChoicesAsync(db.RestrictionGroups, cancellationToken)),
                await ActiveChoicesAsync(db.AttributeNames, cancellationToken),
                QuantityBreakItems(product, price?.Amount),
                await ProductAvailabilityEndpoint.ReadAsync(product, today, http, staff, logger, cancellationToken)));
        });

        products.MapGet("/search", ProductSearchQuery.SearchAsync);
        products.MapPost("/", CreateAsync);
        products.MapGet("/{id:guid}/order-units", ProductOrderUnits.ReadAsync);
        products.MapPut("/{id:guid}/unit", SetUnitAsync);
        products.MapPost("/{id:guid}/base-prices", AddBasePriceAsync);
        products.MapPut("/{id:guid}/quantity-breaks", SetQuantityBreaksAsync);
        products.MapPut("/{id:guid}/classification", SetClassificationAsync);
        products.MapPost("/{id:guid}/attributes", AddAttributeAsync);
        products.MapPut("/{id:guid}/availability", ProductAvailabilityEndpoint.SetAsync);
    }

    private static Task<ProductReferenceItem[]> ActiveChoicesAsync<T>(IQueryable<T> items,
        CancellationToken cancellationToken) where T : NamedReferenceItem => items.AsNoTracking()
        .Where(item => !item.IsArchived).OrderBy(item => item.Name)
        .Select(item => new ProductReferenceItem(item.Id, item.Name, item.IsArchived)).ToArrayAsync(cancellationToken);

    private static async Task<IResult> SetClassificationAsync(Guid id, SetProductClassificationRequest request,
        ProductReferenceAssignments assignments, CancellationToken cancellationToken)
    {
        try
        {
            var result = await assignments.SaveClassificationAsync(id, request, cancellationToken);
            return result.Status switch
            {
                ProductClassificationSaveStatus.Missing => Results.NotFound(),
                ProductClassificationSaveStatus.Invalid => Results.ValidationProblem(result.Errors!.ToDictionary(pair => pair.Key, pair => pair.Value)),
                _ => Results.NoContent()
            };
        }
        catch (DbUpdateConcurrencyException) { return ReferenceConflict(); }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 547 or 1205 })
        { return ReferenceConflict(); }
        catch (SqlException exception) when (exception.Number == 1205) { return ReferenceConflict(); }
    }

    private static async Task<IResult> AddAttributeAsync(Guid id, AddProductAttributeRequest request,
        ProductReferenceAssignments assignments, CancellationToken cancellationToken)
    {
        try
        {
            var result = await assignments.SaveAttributeAsync(id, request, cancellationToken);
            return result.Status switch
            {
                ProductAttributeSaveStatus.Missing => Results.NotFound(),
                ProductAttributeSaveStatus.Invalid => Results.ValidationProblem(result.Errors!.ToDictionary(pair => pair.Key, pair => pair.Value)),
                _ => Results.NoContent()
            };
        }
        catch (DbUpdateConcurrencyException) { return ReferenceConflict(); }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 547 or 1205 })
        { return ReferenceConflict(); }
        catch (SqlException exception) when (exception.Number == 1205) { return ReferenceConflict(); }
    }

    private static IResult ReferenceConflict() => Results.Conflict(new ProductSaveError(string.Empty,
        "The product or a selected reference changed. Reload the record before continuing."));

    private static async Task<IResult> CreateAsync(CreateProductRequest request, CatalogueDbContext db,
        TimeProvider clock, CancellationToken cancellationToken)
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

    private static async Task<IResult> SetUnitAsync(Guid id, SetProductUnitRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        Product? product = await db.Products.Include(product => product.QuantityBreaks)
            .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
        if (product is null) return Results.NotFound();
        if (!QuantityRules.TryCreate(request.Unit, request.QuantityStep, request.MinimumQuantity, out var rules, out var errors))
            return Results.ValidationProblem(errors.ToDictionary(error => error.Key, error => error.Value));
        // WI-062 D5: a break the new rules wouldn't allow must be changed or removed first.
        if (product.BreaksMisfit(rules) is { } misfit)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["Unit"] = [misfit] });
        // Orders already taken keep their own unit (WI-068); head office is shown how many before saving.
        product.SetQuantityRules(rules);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(ToItem(product));
    }

    private static async Task<IResult> AddBasePriceAsync(Guid id, AddProductBasePriceRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        Product? product = await db.Products.Include(product => product.BasePrices)
            .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
        if (product is null) return Results.NotFound();

        Dictionary<string, string[]> errors = [];
        if (request.BasePrice is null) errors["BasePrice"] = ["Enter a base price."];
        else if (!ProductBasePrice.IsValidAmount(request.BasePrice.Value))
            errors["BasePrice"] = [ProductBasePrice.InvalidAmountMessage];
        if (request.EffectiveFrom is null) errors["EffectiveFrom"] = ["Enter an effective from date."];
        if (errors.Count != 0) return Results.ValidationProblem(errors);

        DateOnly effectiveFrom = request.EffectiveFrom!.Value;
        if (product.BasePrices.Any(price => price.EffectiveFrom == effectiveFrom))
            return DuplicatePrice(effectiveFrom);
        product.AddBasePrice(request.BasePrice!.Value, effectiveFrom);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlServerErrors.IsUniqueViolation(exception))
        {
            // A competing insert may have won after the history was loaded.
            if (!await db.ProductBasePrices.AsNoTracking().AnyAsync(price =>
                    price.ProductId == id && price.EffectiveFrom == effectiveFrom, cancellationToken))
                throw;
            return DuplicatePrice(effectiveFrom);
        }
        return Results.Created($"/catalogue/products/{id}",
            new ProductPriceItem(effectiveFrom, request.BasePrice.Value));
    }

    // WI-062 D2: the whole set at once, replacing the product's breaks; D3's rules, field by field.
    private static async Task<IResult> SetQuantityBreaksAsync(Guid id, SetProductQuantityBreaksRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        Product? product = await db.Products.Include(product => product.QuantityBreaks)
            .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
        if (product is null) return Results.NotFound();
        if (request.Breaks is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["Breaks"] = ["Send the product's breaks."] });
        QuantityBreakInput[] breaks = [.. request.Breaks.Select(entry => new QuantityBreakInput(entry?.FromQuantity, entry?.Price))];
        if (QuantityBreakRules.Validate(product.GetQuantityRules(), breaks) is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);
        product.SetQuantityBreaks(breaks);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException || SqlServerErrors.IsUniqueViolation(exception))
        {
            // Another save of this product's breaks landed first.
            return Results.Conflict(new ProductSaveError(string.Empty, "These breaks changed while you were saving. Reload them and try again."));
        }
        return Results.NoContent();
    }

    /// <summary>The product's breaks by quantity, each flagged when it will never apply (WI-062 D4).</summary>
    private static ProductQuantityBreakItem[] QuantityBreakItems(Product product, decimal? basePriceToday) =>
        [.. product.QuantityBreaks.Select(entry => new ProductQuantityBreakItem(entry.FromQuantity, entry.Price,
            entry.IsAboveCheaperBreak(product.QuantityBreaks), entry.IsAboveBase(basePriceToday)))];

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
