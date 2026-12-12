using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.StaffAccess;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Catalogue;

public sealed class ProductRetirementOptions
{
    public int WindowDays { get; set; } = 30;
}

internal sealed class ProductRetirement(CatalogueDbContext catalogue, OrderingDbContext ordering,
    IOptions<ProductRetirementOptions> options, TimeProvider clock)
{
    // Match the assignment preview lifetime and process-local protection. A restart requires another review.
    private static readonly IDataProtector Protector = new EphemeralDataProtectionProvider()
        .CreateProtector("FieldSales.ProductRetirement.v1");

    private sealed record Standing(ProductAvailabilityState State, DateOnly? ExpectedBack, DateTimeOffset? ChangedUtc);
    private sealed record Review(Guid Product, string Actor, Standing Availability, ProductRetirementImpact Impact,
        DateTimeOffset Expires);

    private Task<Standing?> CurrentAsync(Guid id, CancellationToken ct) =>
        catalogue.Products.Where(p => p.Id == id)
            .Select(p => new Standing(p.AvailabilityState, p.ExpectedBack, p.AvailabilityChangedUtc)).SingleOrDefaultAsync(ct);

    public async Task<IResult> PreviewAsync(Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.GetStaffSubject() is not { } actor || string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        Standing? current = await CurrentAsync(id, ct);
        if (current is null) return Results.NotFound();
        if (current.State == ProductAvailabilityState.Unavailable) return Changed();
        DateTimeOffset now = clock.GetUtcNow();
        var impact = await ProductRetirementImpact.ReadAsync(ordering, id, now, options.Value.WindowDays, ct);
        string proof = Protector.Protect(JsonSerializer.Serialize(new Review(id, actor, current, impact, now.AddMinutes(30))));
        return Results.Ok(new RetirementPreview(impact.StockedLocations, impact.RecentOrders, impact.OpenOrders, impact.WindowDays, proof));
    }

    public async Task<IResult> ConfirmAsync(Guid id, ConfirmRetirementRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.GetStaffSubject() is not { } actor || string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        Review? review = ReadReview(request);
        if (review is null || review.Product != id || review.Actor != actor)
            return Results.ValidationProblem(new Dictionary<string, string[]> { [""] = ["Review the impact before retiring this product."] });

        Standing? current = await CurrentAsync(id, ct);
        if (current is null) return Results.NotFound();
        if (current != review.Availability) return Changed();
        DateTimeOffset now = clock.GetUtcNow();
        if (review.Expires <= now || review.Impact != await ProductRetirementImpact.ReadAsync(ordering, id, now, options.Value.WindowDays, ct))
            return Results.Conflict(new ProductSaveError("", "Review the latest impact before making this product unavailable."));

        return await ProductAvailabilityEndpoint.SaveAsync(id,
            new(ProductAvailabilityState.Unavailable, null, current.State, current.ExpectedBack),
            ProductAvailabilityState.Unavailable, actor, now, catalogue, ct);
    }

    private static Review? ReadReview(ConfirmRetirementRequest request)
    {
        if (!request.Confirmed || request.PreviewProof is not { Length: > 0 and <= 16384 }) return null;
        try { return JsonSerializer.Deserialize<Review>(Protector.Unprotect(request.PreviewProof)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }

    private static IResult Changed() => Results.Conflict(new ProductSaveError("", ProductAvailabilityEndpoint.Changed));
}
