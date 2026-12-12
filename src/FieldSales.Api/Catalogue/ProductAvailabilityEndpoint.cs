using System.Security.Claims;
using FieldSales.Catalogue.Contracts;
using FieldSales.Pricing;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

/// <summary>WI-076 (T-8.1.1, H-14): head office sets a product's availability. Only the availability changes: price, unit, breaks and
/// everything else stand (US-008b S3, S4). Orders already captured are untouched (S6).</summary>
public static class ProductAvailabilityEndpoint
{
    public const string Changed = "Availability changed since you opened this. Check it and save again.";

    public static async Task<IResult> SetAsync(Guid id, SetProductAvailabilityRequest? request, ClaimsPrincipal user,
        CatalogueDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request?.State is not { } state) return Invalid("State", Product.StateNotOffered);
        DateTimeOffset now = clock.GetUtcNow();
        if (Product.AvailabilityProblem(state, request.ExpectedBack, BusinessCalendar.Today(now)) is { } problem)
            return Invalid(problem.Field, problem.Error);
        // The change is recorded against the staff subject, so a caller without one can't make it.
        if (user.GetStaffSubject() is not { } changedBy || string.IsNullOrWhiteSpace(changedBy)) return Results.Forbid();
        return await SaveAsync(id, request, state, changedBy, now, db, cancellationToken);
    }

    internal static async Task<IResult> SaveAsync(Guid id, SetProductAvailabilityRequest request, ProductAvailabilityState state,
        string changedBy, DateTimeOffset now, CatalogueDbContext db, CancellationToken cancellationToken)
    {
        ProductAvailabilityState? current = request.CurrentState;
        DateOnly? currentBack = request.CurrentExpectedBack;
        if (state == current && request.ExpectedBack == currentBack)
        {
            // Saving what the panel showed changes nothing, so who last changed it and when stand.
            if (await db.Products.AsNoTracking().AnyAsync(
                    product => product.Id == id && product.AvailabilityState == current && product.ExpectedBack == currentBack,
                    cancellationToken))
                return Results.NoContent();
            return await MismatchAsync(id, db, cancellationToken);
        }
        // One guarded update: it applies only while the availability is still what the panel showed (D8).
        int changed = await db.Products
            .Where(product => product.Id == id && product.AvailabilityState == current && product.ExpectedBack == currentBack)
            .ExecuteUpdateAsync(set => set
                .SetProperty(product => product.AvailabilityState, state)
                .SetProperty(product => product.ExpectedBack, request.ExpectedBack)
                .SetProperty(product => product.AvailabilityChangedUtc, now)
                .SetProperty(product => product.AvailabilityChangedBy, changedBy), cancellationToken);
        return changed == 1 ? Results.NoContent() : await MismatchAsync(id, db, cancellationToken);
    }

    // The availability wasn't what the panel showed: changed meanwhile, or the product is gone.
    private static async Task<IResult> MismatchAsync(Guid id, CatalogueDbContext db, CancellationToken cancellationToken) =>
        await db.Products.AsNoTracking().AnyAsync(product => product.Id == id, cancellationToken)
            ? Results.Conflict(new ProductSaveError(string.Empty, Changed))
            : Results.NotFound();

    /// <summary>The record's availability, with the changer's name when the staff directory knows it.</summary>
    public static async Task<ProductAvailabilityItem> ReadAsync(Product product, DateOnly today, HttpContext http, IStaffDirectory staff,
        ILogger logger, CancellationToken cancellationToken)
    {
        Orderability orderability = ProductOrderability.Of(product.AvailabilityFacts);
        string? changedBy = product.AvailabilityChangedBy;
        if (changedBy is not null
            && await StaffNames.ReadAsync(http, staff, [changedBy], logger, cancellationToken) is { } names)
            changedBy = names.GetValueOrDefault(changedBy, changedBy);
        return new(product.AvailabilityState, product.ExpectedBack, orderability.IsOrderable,
            ProductAvailabilityText.Label(orderability, today), product.AvailabilityChangedUtc, changedBy);
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
