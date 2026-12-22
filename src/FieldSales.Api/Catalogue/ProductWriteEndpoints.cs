using FieldSales.Quantities;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

internal static class ProductWriteEndpoints
{
    internal static Task<IResult> SetClassificationAsync(Guid id, SetProductClassificationRequest request,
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
    internal static Task<IResult> AddAttributeAsync(Guid id, AddProductAttributeRequest request,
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

    internal static async Task<IResult> CreateAsync(CreateProductRequest request, CatalogueDbContext db,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        (Dictionary<string, string[]> errors, QuantityRules? rules) = await ValidateCreateAsync(request, db, cancellationToken);
        if (errors.Count != 0) return Results.ValidationProblem(errors);

        string code = request.Code!.Trim();
        Product? existing = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(product => product.Code == code, cancellationToken);
        if (existing is not null) return Duplicate(existing);

        Product added = Product.Create(code, request.Name!, request.CategoryId!.Value,
            request.BasePrice!.Value, ProductEndpoints.Today(clock), rules!);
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
        return Results.Created($"/catalogue/products/{added.Id}", ProductEndpoints.ToItem(added));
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
        ProductEndpoints.ValidateBasePrice(request.BasePrice, errors);
        return (errors, rules);
    }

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

    private static IResult Duplicate(Product product) => Results.Conflict(new ProductSaveError("Code",
        $"Code {product.Code} is already used by {product.Name}"));
}
