using System.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

/// <summary>Storage boundary for the later assignment editor. Reads and writes share one transaction.</summary>
public sealed class ProductBrandAssignments(CatalogueDbContext db)
{
    public Task SetAsync(Guid productId, Guid? primaryId, IReadOnlyList<Guid> alternativeIds,
        CancellationToken cancellationToken = default) => CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
    {
        var product = await db.Products.Include(product => product.AlternativeBrands)
            .SingleAsync(product => product.Id == productId, cancellationToken);
        var ids = alternativeIds.Concat(primaryId is Guid primary ? [primary] : Array.Empty<Guid>()).Distinct().ToArray();
        var brands = await db.Brands.Where(brand => ids.Contains(brand.Id)).ToDictionaryAsync(brand => brand.Id, cancellationToken);
        if (brands.Count != ids.Length) throw new ArgumentException("A selected brand no longer exists.");
        product.SetBrands(primaryId is Guid id ? brands[id] : null, alternativeIds.Select(id => brands[id]).ToArray());
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);
}
