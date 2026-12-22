using FieldSales.Api.Ordering;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

/// <summary>How many received orders reference a product in each unit (WI-068, T-1.4.2), so head office sees which orders keep
/// the old unit before changing it. Orders still being taken on tablets aren't on the server and aren't counted.</summary>
public static class ProductOrderUnits
{
    public static async Task<IResult> ReadAsync(Guid id, CatalogueDbContext catalogue, OrderingDbContext ordering,
        CancellationToken cancellationToken)
    {
        if (!await catalogue.Products.AnyAsync(product => product.Id == id, cancellationToken)) return Results.NotFound();
        return Results.Ok(await CountAsync(ordering, id, cancellationToken));
    }

    /// <summary>Most orders first. Distinct (OrderId, ProductId, Unit) rows are maintained append-only in
    /// <see cref="OrderingDbContext.OrderProductUnits"/> when orders are received, so this count seeks the covering
    /// (ProductId, Unit) index without scanning <see cref="ReceivedWork.Body"/>.</summary>
    public static async Task<ProductOrderUnit[]> CountAsync(OrderingDbContext ordering, Guid productId, CancellationToken cancellationToken)
    {
        var counts = await ordering.OrderProductUnits
            .AsNoTracking()
            .Where(item => item.ProductId == productId)
            .GroupBy(item => item.Unit)
            .Select(group => new { Unit = group.Key, Orders = group.Count() })
            .ToArrayAsync(cancellationToken);
        return [.. counts.OrderByDescending(count => count.Orders).ThenBy(count => count.Unit, StringComparer.Ordinal)
            .Select(count => new ProductOrderUnit(count.Unit, count.Orders))];
    }
}
