using FieldSales.Api.Catalogue;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>What accepting an order needs from the catalogue: each product's availability as it stands now (T-8.4.1). The
/// catalogue is a separate database, so this is read before the order's own transaction and never inside it.</summary>
public interface IOrderProductAvailability
{
    /// <summary>The facts for each of <paramref name="products"/> the catalogue knows. A product it doesn't know is left out.</summary>
    Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAsync(IReadOnlyCollection<Guid> products, CancellationToken ct);
}

/// <summary>The products' availability from the Catalogue database. Ranges (E9) and Run-out Remaining (E10) join the facts later.</summary>
public sealed class CatalogueOrderProductAvailability(CatalogueDbContext catalogue) : IOrderProductAvailability
{
    public async Task<IReadOnlyDictionary<Guid, ProductAvailabilityFacts>> ReadAsync(IReadOnlyCollection<Guid> products, CancellationToken ct) =>
        await catalogue.Products.AsNoTracking().Where(product => products.Contains(product.Id))
            .Select(product => new { product.Id, Facts = new ProductAvailabilityFacts(product.AvailabilityState, product.ExpectedBack, RangeStanding.Unranged, null) })
            .ToDictionaryAsync(product => product.Id, product => product.Facts, ct);
}
