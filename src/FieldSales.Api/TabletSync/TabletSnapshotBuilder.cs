using FieldSales.Api.Catalogue;
using FieldSales.Api.Coverage;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Api.TabletSync;

/// <summary>Builds one rep's Morning Snapshot on demand.</summary>
/// <remarks>
/// Locations come from T-3.1.1's resolver, never a copy of its rule. Product visibility uses
/// <see cref="RestrictedProductVisibility"/> with the rep's current permissions, read in the same
/// catalogue transaction as the products and their facts.
/// The directory and catalogue are each read in one serializable transaction. The 1.3 history families (T-5.4.1) and the 1.4
/// last Call's gaps (T-5.1.5) are read from received work afterwards and keep only the rep's Locations and the products included
/// here. The 1.6 pricing families (T-6.4.2) are read in a catalogue transaction of their own and keep only the tiers the served
/// customers hold and the products included here. The 1.7 sent order statuses (T-7.5.1) are read from the ordering database
/// last and keep only the rep's own orders at the rep's Locations; the 1.9 removed lines (T-8.5.1) are read with them.
/// </remarks>
public sealed class TabletSnapshotBuilder(
    IDirectorySnapshotReader directory,
    ICatalogueSnapshotReader catalogue,
    IOrderingSnapshotReader ordering,
    TimeProvider clock)
{
    public async Task<TabletSnapshot> BuildAsync(string repSubject, CancellationToken ct)
    {
        repSubject = CoverageSubjects.Validate(repSubject, "RepSubject");
        DateTimeOffset builtUtc = clock.GetUtcNow();
        DateOnly buildDate = ProductEndpoints.Today(clock);
        SnapshotLocation[] locations = await directory.ReadLocationsAsync(repSubject, ct);
        (SnapshotCategory[] categories, SnapshotProduct[] products, SnapshotBasePrice[] prices, SnapshotProductAttribute[] attributes) =
            await catalogue.ReadCatalogueAsync(repSubject, buildDate, ct);
        HashSet<Guid> shops = [.. locations.Select(location => location.Id)];
        HashSet<Guid> included = [.. products.Select(product => product.Id)];
        SnapshotStockCheckLine[] lastChecks = await ordering.ReadLastStockChecksAsync(shops, included, ct);
        SnapshotRecentOrderLine[] recentOrders = await ordering.ReadRecentOrdersAsync(shops, included, ct);
        SnapshotLastCallLowLine[] lastCallGaps = await ordering.ReadLastCallLowLinesAsync(shops, included, ct);
        (SnapshotPriceTier[] tiers, SnapshotPriceTierTerm[] terms, SnapshotCustomerTier[] held, SnapshotQuantityBreak[] breaks) =
            await catalogue.ReadPricingAsync([.. locations.Select(location => location.CustomerId).Distinct()], included, ct);
        (SnapshotSentOrder[] sent, SnapshotOrderDespatch[] despatches, SnapshotRemovedLine[] removed) =
            await ordering.ReadSentOrdersAsync(repSubject, shops, builtUtc, ct);
        var manifest = new SnapshotManifest(SnapshotContract.Schema, SnapshotContract.CurrentVersion, repSubject,
            builtUtc, buildDate, new(locations.Length, categories.Length, products.Length, prices.Length, attributes.Length,
                lastChecks.Length, recentOrders.Length, lastCallGaps.Length, tiers.Length, terms.Length, held.Length, breaks.Length,
                sent.Length, despatches.Length, removed.Length));
        return new(manifest, locations, categories, products, prices, attributes, lastChecks, recentOrders, lastCallGaps,
            tiers, terms, held, breaks, sent, despatches, removed);
    }
}
