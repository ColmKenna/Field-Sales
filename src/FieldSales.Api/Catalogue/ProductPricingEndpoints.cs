using System.Globalization;
using FieldSales.Quantities;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

internal static class ProductPricingEndpoints
{
    private const string ProductChanged = "This product changed while you were saving. Reload it and try again.";
    private const string BreaksChanged = "These breaks changed while you were saving. Reload them and try again.";

    internal static async Task<IResult> SetUnitAsync(Guid id, SetProductUnitRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (!QuantityRules.TryCreate(request.Unit, request.QuantityStep, request.MinimumQuantity, out var accepted, out var errors))
            return await ProductEndpoints.ProductExistsAsync(db, id, cancellationToken)
                ? Results.ValidationProblem(errors.ToDictionary(error => error.Key, error => error.Value))
                : Results.NotFound();
        QuantityRules rules = accepted;
        // Serializable, so a break saved meanwhile can't slip past the misfit check.
        return await ProductEndpoints.RunSerializableMutationAsync(db, async transaction =>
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
            return Results.Ok(ProductEndpoints.ToItem(product));
        }, ProductChanged, catchUniqueViolation: false, cancellationToken);
    }

    internal static async Task<IResult> AddBasePriceAsync(Guid id, AddProductBasePriceRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (!await ProductEndpoints.ProductExistsAsync(db, id, cancellationToken)) return Results.NotFound();

        Dictionary<string, string[]> errors = [];
        ProductEndpoints.ValidateBasePrice(request.BasePrice, errors);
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

    // WI-062 D2: the whole set at once, replacing the product's breaks; D3's rules, field by field.
    internal static async Task<IResult> SetQuantityBreaksAsync(Guid id, SetProductQuantityBreaksRequest request,
        CatalogueDbContext db, CancellationToken cancellationToken)
    {
        if (request.Breaks is null)
            return await ProductEndpoints.ProductExistsAsync(db, id, cancellationToken)
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["Breaks"] = ["Send the product's breaks."] })
                : Results.NotFound();
        QuantityBreakInput[] breaks = [.. request.Breaks.Select(entry => new QuantityBreakInput(entry?.FromQuantity, entry?.Price))];
        // Serializable, so a unit change saved meanwhile can't leave breaks the new unit doesn't allow.
        return await ProductEndpoints.RunSerializableMutationAsync(db, async transaction =>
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
        }, BreaksChanged, catchUniqueViolation: true, cancellationToken);
    }

    private static Task<bool> HasPriceOnAsync(CatalogueDbContext db, Guid id, DateOnly effectiveFrom,
        CancellationToken cancellationToken) => db.ProductBasePrices.AsNoTracking()
        .AnyAsync(price => price.ProductId == id && price.EffectiveFrom == effectiveFrom, cancellationToken);

    private static IResult DuplicatePrice(DateOnly effectiveFrom) => Results.Conflict(
        new ProductSaveError("EffectiveFrom",
            $"A price already starts on {effectiveFrom.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} — edit it instead"));
}
