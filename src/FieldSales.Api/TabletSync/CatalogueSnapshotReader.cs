using System.Data;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Coverage;
using FieldSales.Snapshot.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.TabletSync;

/// <summary>Reads the visible catalogue and pricing terms for a Morning Snapshot.</summary>
public interface ICatalogueSnapshotReader
{
    Task<(SnapshotCategory[] Categories, SnapshotProduct[] Products, SnapshotBasePrice[] BasePrices, SnapshotProductAttribute[] Attributes)>
        ReadCatalogueAsync(string repSubject, DateOnly buildDate, CancellationToken ct);

    Task<(SnapshotPriceTier[] Tiers, SnapshotPriceTierTerm[] Terms, SnapshotCustomerTier[] Held, SnapshotQuantityBreak[] Breaks)>
        ReadPricingAsync(Guid[] customerIds, HashSet<Guid> included, CancellationToken ct);
}

internal sealed class CatalogueSnapshotReader(CatalogueDbContext catalogue, RestrictionPermissionReader permissions)
    : ICatalogueSnapshotReader
{
    public Task<(SnapshotCategory[] Categories, SnapshotProduct[] Products, SnapshotBasePrice[] BasePrices, SnapshotProductAttribute[] Attributes)>
        ReadCatalogueAsync(string repSubject, DateOnly buildDate, CancellationToken ct) =>
        CatalogueTransactions.RunAsync(catalogue, IsolationLevel.Serializable, async () =>
        {
            IReadOnlyCollection<Guid> permittedGroupIds = await permissions.CurrentGroupIdsAsync(repSubject, ct);
            IQueryable<Product> visibleProducts = catalogue.Products.AsNoTracking()
                .VisibleToRep(catalogue.RestrictionGroups, permittedGroupIds);
            var products = await visibleProducts
                .Select(product => new
                {
                    product.Id, product.Code, product.Name, product.CategoryId, product.Unit, product.QuantityStep,
                    product.MinimumQuantity, product.ParentProductId, product.AvailabilityState, product.ExpectedBack
                }).ToArrayAsync(ct);
            HashSet<Guid> included = [.. products.Select(product => product.Id)];
            // Use the same inclusion predicate and catalogue transaction as the products themselves.
            SnapshotProductAttribute[] attributes = await (from value in catalogue.ProductAttributeValues.AsNoTracking()
                join product in visibleProducts on value.ProductId equals product.Id
                join name in catalogue.AttributeNames on value.AttributeNameId equals name.Id
                orderby value.ProductId, value.Position
                select new SnapshotProductAttribute(value.ProductId, value.Position, name.Name, value.Value, name.IsArchived))
                .ToArrayAsync(ct);
            // The price in effect on the build date and every later one; superseded prices are left in the database. A product's
            // dates are unique, so the effective entry is the one at its latest date on or before the build date, which SQL Server
            // finds by seeking the (ProductId, EffectiveFrom) key.
            SnapshotBasePrice[] basePrices = await (from price in catalogue.ProductBasePrices.AsNoTracking()
                                                    join product in visibleProducts on price.ProductId equals product.Id
                                                    where price.EffectiveFrom > buildDate
                                                        || price.EffectiveFrom == catalogue.ProductBasePrices
                                                            .Where(earlier => earlier.ProductId == price.ProductId
                                                                && earlier.EffectiveFrom <= buildDate)
                                                            .Max(earlier => (DateOnly?)earlier.EffectiveFrom)
                                                    orderby price.ProductId, price.EffectiveFrom
                                                    select new SnapshotBasePrice(price.ProductId, price.EffectiveFrom, price.Amount))
                .ToArrayAsync(ct);
            Dictionary<Guid, SnapshotCategory> categories = await catalogue.Categories.AsNoTracking()
                .Select(category => new SnapshotCategory(category.Id, category.ParentId, category.Name))
                .ToDictionaryAsync(category => category.Id, ct);

            // Only the categories on the path to an included product, so breadcrumbs resolve on the tablet.
            HashSet<Guid> path = [];
            foreach (Guid categoryId in products.Select(product => product.CategoryId).Distinct())
            {
                Guid? next = categoryId;
                while (next is Guid id && path.Add(id)) next = categories[id].ParentId;
            }

            return (path.Select(id => categories[id]).OrderBy(category => category.Id).ToArray(),
                products.Select(product => new SnapshotProduct(product.Id, product.Code, product.Name, product.CategoryId,
                        product.Unit, product.QuantityStep, product.MinimumQuantity,
                        product.ParentProductId is Guid parent && included.Contains(parent) ? parent : null)
                    { AvailabilityState = product.AvailabilityState, ExpectedBack = product.ExpectedBack })
                    .OrderBy(product => product.Code, StringComparer.Ordinal).ThenBy(product => product.Id).ToArray(),
                basePrices, attributes);
        }, ct);

    // T-6.4.2 (WI-064 D1): what the tablet prices with — the tiers the customers of the rep's Locations hold (WI-063), those tiers'
    // terms for the products included here, and those products' quantity breaks (WI-062). Terms only, never a resolved price.
    public Task<(SnapshotPriceTier[] Tiers, SnapshotPriceTierTerm[] Terms, SnapshotCustomerTier[] Held, SnapshotQuantityBreak[] Breaks)>
        ReadPricingAsync(Guid[] customerIds, HashSet<Guid> included, CancellationToken ct) =>
        CatalogueTransactions.RunAsync(catalogue, IsolationLevel.Serializable, async () =>
        {
            SnapshotCustomerTier[] held = [.. (await catalogue.CustomerPriceTiers.AsNoTracking()
                    .Where(link => customerIds.Contains(link.CustomerId))
                    .Select(link => new { link.CustomerId, link.PriceTierId }).ToArrayAsync(ct))
                .Select(link => new SnapshotCustomerTier(link.CustomerId, link.PriceTierId))
                .OrderBy(link => link.CustomerId).ThenBy(link => link.TierId)];
            Guid[] tierIds = [.. held.Select(link => link.TierId).Distinct()];
            SnapshotPriceTier[] tiers = [.. (await catalogue.PriceTiers.AsNoTracking().Where(tier => tierIds.Contains(tier.Id))
                    .Select(tier => new { tier.Id, tier.Name, tier.Shape, tier.PercentOff }).ToArrayAsync(ct))
                .Select(tier => new SnapshotPriceTier(tier.Id, tier.Name,
                    tier.Shape == FieldSales.Api.Pricing.PriceTierShape.PriceList ? SnapshotTierShapes.PriceList : SnapshotTierShapes.Percentage,
                    tier.PercentOff))
                .OrderBy(tier => tier.Id)];
            // Only the included products' terms and breaks are read; the rest of the catalogue stays in the database.
            Guid[] productIds = [.. included];
            SnapshotPriceTierTerm[] terms = [.. (await catalogue.PriceTierOverrides.AsNoTracking()
                    .Where(entry => tierIds.Contains(entry.PriceTierId) && productIds.Contains(entry.ProductId))
                    .Select(entry => new { entry.PriceTierId, entry.ProductId, entry.PercentOff, entry.FixedPrice }).ToArrayAsync(ct))
                .Select(entry => new SnapshotPriceTierTerm(entry.PriceTierId, entry.ProductId, entry.PercentOff, entry.FixedPrice))
                .OrderBy(entry => entry.TierId).ThenBy(entry => entry.ProductId)];
            SnapshotQuantityBreak[] breaks = [.. (await catalogue.ProductQuantityBreaks.AsNoTracking()
                    .Where(entry => productIds.Contains(entry.ProductId))
                    .Select(entry => new { entry.ProductId, entry.FromQuantity, entry.Price }).ToArrayAsync(ct))
                .Select(entry => new SnapshotQuantityBreak(entry.ProductId, entry.FromQuantity, entry.Price))
                .OrderBy(entry => entry.ProductId).ThenBy(entry => entry.FromQuantity)];
            return (tiers, terms, held, breaks);
        }, ct);
}
