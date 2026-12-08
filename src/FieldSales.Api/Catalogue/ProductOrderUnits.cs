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

    /// <summary>Most orders first. An order's lines stay in its received body as the tablet sent them (WI-039 D6), each with its
    /// own unit, so the count reads them there in the database rather than loading every order.</summary>
    public static async Task<ProductOrderUnit[]> CountAsync(OrderingDbContext ordering, Guid productId, CancellationToken cancellationToken)
    {
        UnitCount[] counts = await ordering.Database.SqlQuery<UnitCount>($"""
            SELECT [line].[Unit], COUNT(DISTINCT [o].[Id]) AS [Orders]
            FROM [Orders] AS [o]
            INNER JOIN [ReceivedWork] AS [w] ON [w].[Id] = [o].[Id]
            CROSS APPLY OPENJSON([w].[Body], '$.lines')
                WITH ([ProductId] uniqueidentifier '$.productId', [Unit] nvarchar(20) '$.unit') AS [line]
            WHERE [line].[ProductId] = {productId} AND [line].[Unit] IS NOT NULL
            GROUP BY [line].[Unit]
            """).ToArrayAsync(cancellationToken);
        return [.. counts.OrderByDescending(count => count.Orders).ThenBy(count => count.Unit, StringComparer.Ordinal)
            .Select(count => new ProductOrderUnit(count.Unit, count.Orders))];
    }

    private sealed class UnitCount
    {
        public string Unit { get; init; } = "";
        public int Orders { get; init; }
    }
}
