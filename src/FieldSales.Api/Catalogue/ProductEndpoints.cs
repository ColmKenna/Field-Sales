using System.Data;
using System.Security.Claims;
using FieldSales.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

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

        products.MapGet("/category-choices", ProductReadEndpoints.GetCategoryChoicesAsync);
        products.MapGet("/{id:guid}", ProductReadEndpoints.GetByIdAsync);
        products.MapGet("/search", ProductSearchQuery.SearchAsync);
        products.MapPost("/", ProductWriteEndpoints.CreateAsync);
        products.MapGet("/{id:guid}/order-units", ProductOrderUnits.ReadAsync);
        products.MapPut("/{id:guid}/unit", ProductPricingEndpoints.SetUnitAsync);
        products.MapPost("/{id:guid}/base-prices", ProductPricingEndpoints.AddBasePriceAsync);
        products.MapPut("/{id:guid}/quantity-breaks", ProductPricingEndpoints.SetQuantityBreaksAsync);
        products.MapPut("/{id:guid}/classification", ProductWriteEndpoints.SetClassificationAsync);
        products.MapPost("/{id:guid}/attributes", ProductWriteEndpoints.AddAttributeAsync);
        products.MapPut("/{id:guid}/availability", ProductAvailabilityEndpoint.SetAsync);
        products.MapGet("/{id:guid}/retirement-impact", (Guid id, ProductRetirement retirement, ClaimsPrincipal user, CancellationToken ct) =>
            retirement.PreviewAsync(id, user, ct));
        products.MapPost("/{id:guid}/retirement", (Guid id, ConfirmRetirementRequest request, ProductRetirement retirement,
            ClaimsPrincipal user, CancellationToken ct) => retirement.ConfirmAsync(id, request, user, ct));
    }

    internal static Task<bool> ProductExistsAsync(CatalogueDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Products.AsNoTracking().AnyAsync(product => product.Id == id, cancellationToken);

    internal static void ValidateBasePrice(decimal? basePrice, Dictionary<string, string[]> errors)
    {
        if (basePrice is null) errors["BasePrice"] = ["Enter a base price."];
        else if (!ProductBasePrice.IsValidAmount(basePrice.Value))
            errors["BasePrice"] = [ProductBasePrice.InvalidAmountMessage];
    }

    internal static async Task<IResult> RunSerializableMutationAsync(CatalogueDbContext db,
        Func<IDbContextTransaction, Task<IResult>> operation, string conflictMessage,
        bool catchUniqueViolation, CancellationToken cancellationToken)
    {
        try
        {
            return await CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, operation, cancellationToken);
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException
            || SqlServerErrors.IsReferenceOrDeadlockConflict(exception)
            || (catchUniqueViolation && SqlServerErrors.IsUniqueViolation(exception)))
        {
            return Results.Conflict(new ProductSaveError(string.Empty, conflictMessage));
        }
    }

    internal static ProductCategoryChoice[] BuildCategoryChoices(IReadOnlyList<Category> categories, CategoryTree tree) =>
        categories.Select(category => new ProductCategoryChoice(category.Id, tree.Path(category.Id)))
            .OrderBy(choice => choice.Path, StringComparer.OrdinalIgnoreCase).ThenBy(choice => choice.Id).ToArray();

    internal static ProductItem ToItem(Product product) =>
        new(product.Id, product.Code, product.Name, product.CategoryId, product.Unit,
            product.QuantityStep, product.MinimumQuantity);

    /// <summary>The business day (Europe/Dublin), shared with the tablet (WI-059 D1).</summary>
    internal static DateOnly Today(TimeProvider clock) => BusinessCalendar.Today(clock.GetUtcNow());
}
