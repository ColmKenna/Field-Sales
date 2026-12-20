using System.Data;
using System.Text.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Coverage;
using FieldSales.Api.Directory;
using FieldSales.Api.Ordering;
using FieldSales.Calls.Contracts;
using FieldSales.Directory.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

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
public sealed class TabletSnapshotBuilder(DirectoryDbContext directory, CoverageOwnershipReader ownership,
    CatalogueDbContext catalogue, RestrictionPermissionReader permissions, OrderingDbContext ordering,
    IOptions<TabletSnapshotOptions> options, TimeProvider clock)
{
    public async Task<TabletSnapshot> BuildAsync(string repSubject, CancellationToken ct)
    {
        repSubject = CoverageSubjects.Validate(repSubject, "RepSubject");
        DateTimeOffset builtUtc = clock.GetUtcNow();
        DateOnly buildDate = ProductEndpoints.Today(clock);
        SnapshotLocation[] locations = await ReadLocationsAsync(repSubject, ct);
        (SnapshotCategory[] categories, SnapshotProduct[] products, SnapshotBasePrice[] prices, SnapshotProductAttribute[] attributes) =
            await ReadCatalogueAsync(repSubject, buildDate, ct);
        HashSet<Guid> shops = [.. locations.Select(location => location.Id)];
        HashSet<Guid> included = [.. products.Select(product => product.Id)];
        SnapshotStockCheckLine[] lastChecks = await ReadLastStockChecksAsync(shops, included, ct);
        SnapshotRecentOrderLine[] recentOrders = await ReadRecentOrdersAsync(shops, included, ct);
        SnapshotLastCallLowLine[] lastCallGaps = await ReadLastCallLowLinesAsync(shops, included, ct);
        (SnapshotPriceTier[] tiers, SnapshotPriceTierTerm[] terms, SnapshotCustomerTier[] held, SnapshotQuantityBreak[] breaks) =
            await ReadPricingAsync([.. locations.Select(location => location.CustomerId).Distinct()], included, ct);
        (SnapshotSentOrder[] sent, SnapshotOrderDespatch[] despatches, SnapshotRemovedLine[] removed) =
            await ReadSentOrdersAsync(repSubject, shops, builtUtc, ct);
        var manifest = new SnapshotManifest(SnapshotContract.Schema, SnapshotContract.CurrentVersion, repSubject,
            builtUtc, buildDate, new(locations.Length, categories.Length, products.Length, prices.Length, attributes.Length,
                lastChecks.Length, recentOrders.Length, lastCallGaps.Length, tiers.Length, terms.Length, held.Length, breaks.Length,
                sent.Length, despatches.Length, removed.Length));
        return new(manifest, locations, categories, products, prices, attributes, lastChecks, recentOrders, lastCallGaps,
            tiers, terms, held, breaks, sent, despatches, removed);
    }

    // T-7.5.1 (WI-075 D1): the status of the rep's own recent orders at their assigned Locations, the reason only for a rejected
    // one (never a hold note), and what the warehouse despatched of each line, per day. T-8.5.1 (WI-081 D6) adds the date each was
    // taken and the lines removed from the accepted ones.
    private async Task<(SnapshotSentOrder[], SnapshotOrderDespatch[], SnapshotRemovedLine[])> ReadSentOrdersAsync(string repSubject,
        HashSet<Guid> shops, DateTimeOffset builtUtc, CancellationToken ct)
    {
        Guid[] locationIds = [.. shops];
        DateTimeOffset since = builtUtc.AddDays(-options.Value.SentOrderDays);
        var orders = await ordering.Orders.AsNoTracking()
            .Where(order => order.CapturingRep == repSubject && order.ReceivedUtc >= since && locationIds.Contains(order.LocationId))
            .Select(order => new { order.Id, order.LocationId, order.Status, order.RejectionReason, order.TakenOn })
            .ToArrayAsync(ct);
        Guid[] accepted = [.. orders.Where(order => order.Status == OrderLifecycleStatus.Accepted).Select(order => order.Id)];
        var despatched = await (from line in ordering.DespatchLines.AsNoTracking()
                                join despatch in ordering.Despatches on new { line.OrderId, line.Number } equals new { despatch.OrderId, despatch.Number }
                                where accepted.Contains(line.OrderId)
                                group line by new { line.OrderId, line.LineId, despatch.DespatchedOn } into day
                                select new { day.Key.OrderId, day.Key.LineId, day.Key.DespatchedOn, Quantity = day.Sum(line => line.Quantity) })
            .ToArrayAsync(ct);
        return ([.. orders.OrderBy(order => order.Id).Select(order => new SnapshotSentOrder(order.Id, order.LocationId, Status(order.Status),
                order.Status == OrderLifecycleStatus.Rejected ? order.RejectionReason : null, order.TakenOn))],
            [.. despatched.OrderBy(row => row.OrderId).ThenBy(row => row.LineId).ThenBy(row => row.DespatchedOn)
                .Select(row => new SnapshotOrderDespatch(row.OrderId, row.LineId, row.DespatchedOn, row.Quantity))],
            await ReadRemovedLinesAsync(accepted, ct));
    }

    // The lines removed from these accepted orders, each order's in the order they were captured, named as they were captured.
    private async Task<SnapshotRemovedLine[]> ReadRemovedLinesAsync(Guid[] accepted, CancellationToken ct)
    {
        var removed = await ordering.OrderRemovedLines.AsNoTracking().Where(line => accepted.Contains(line.OrderId))
            .Select(line => new { line.OrderId, line.LineId, line.ReasonText, line.RemovedUtc, line.ToldUtc }).ToArrayAsync(ct);
        if (removed.Length == 0) return [];
        Guid[] orderIds = [.. removed.Select(line => line.OrderId).Distinct()];
        var bodies = await ordering.ReceivedWork.AsNoTracking().Where(item => orderIds.Contains(item.Id))
            .Select(item => new { item.Id, item.Body }).ToArrayAsync(ct);
        // An order received before line ids were checked can repeat one; its first line is the one that was removed.
        Dictionary<(Guid OrderId, Guid LineId), (int Position, string Name)> captured = [];
        foreach (var body in bodies)
        {
            IReadOnlyList<OrderLine> lines = JsonSerializer.Deserialize(body.Body, OrderJsonContext.Default.TabletOrder)!.Lines;
            for (int position = 0; position < lines.Count; position++)
                captured.TryAdd((body.Id, lines[position].Id), (position, lines[position].ProductName));
        }
        return [.. removed.Select(line => (Line: line, Captured: captured[(line.OrderId, line.LineId)]))
            .OrderBy(row => row.Line.OrderId).ThenBy(row => row.Captured.Position)
            .Select(row => new SnapshotRemovedLine(row.Line.OrderId, row.Line.LineId, row.Captured.Name, row.Line.ReasonText,
                row.Line.RemovedUtc, row.Line.ToldUtc))];
    }

    private static string Status(OrderLifecycleStatus status) => status switch
    {
        OrderLifecycleStatus.Pending => SnapshotOrderStatuses.Pending,
        OrderLifecycleStatus.Held => SnapshotOrderStatuses.Held,
        OrderLifecycleStatus.Accepted => SnapshotOrderStatuses.Accepted,
        OrderLifecycleStatus.Rejected => SnapshotOrderStatuses.Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Not an order status.")
    };

    // T-6.4.2 (WI-064 D1): what the tablet prices with — the tiers the customers of the rep's Locations hold (WI-063), those tiers'
    // terms for the products included here, and those products' quantity breaks (WI-062). Terms only, never a resolved price.
    private Task<(SnapshotPriceTier[], SnapshotPriceTierTerm[], SnapshotCustomerTier[], SnapshotQuantityBreak[])> ReadPricingAsync(
        Guid[] customerIds, HashSet<Guid> included, CancellationToken ct) =>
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

    // The gaps each Location's most recent Call left (T-5.1.5): its Low products minus every product on any order at that
    // Location taken on or after the Call's date, whatever the order's status ("any order since the date", WI-053).
    private async Task<SnapshotLastCallLowLine[]> ReadLastCallLowLinesAsync(HashSet<Guid> shops, HashSet<Guid> included,
        CancellationToken ct)
    {
        Guid[] locationIds = [.. shops];
        // The most recent Call by the date it was made, then when it was saved; any channel, whoever recorded it.
        Guid[] lastCallIds = await ordering.Calls.AsNoTracking()
            .Where(call => locationIds.Contains(call.LocationId))
            .GroupBy(call => call.LocationId)
            .Select(group => group.OrderByDescending(call => call.CalledOn).ThenByDescending(call => call.SavedAt)
                .ThenByDescending(call => call.Id).Select(call => call.Id).First())
            .ToArrayAsync(ct);
        var low = await (from entry in ordering.CallStockEntries.AsNoTracking()
                         where lastCallIds.Contains(entry.CallId) && entry.Low
                         join call in ordering.Calls on entry.CallId equals call.Id
                         select new { call.LocationId, CallId = call.Id, call.CalledOn, entry.ProductId }).ToArrayAsync(ct);
        low = [.. low.Where(line => included.Contains(line.ProductId))];
        if (low.Length == 0) return [];
        Guid[] gapCallIds = [.. low.Select(line => line.CallId).Distinct()];
        Guid[] orderIds = await (from order in ordering.Orders.AsNoTracking()
                                 join call in ordering.Calls on order.LocationId equals call.LocationId
                                 where gapCallIds.Contains(call.Id) && order.TakenOn >= call.CalledOn
                                 select order.Id).Distinct().ToArrayAsync(ct);
        // An order's lines stay in its received body, as accepted from the tablet.
        string[] bodies = await ordering.ReceivedWork.AsNoTracking().Where(item => orderIds.Contains(item.Id))
            .Select(item => item.Body).ToArrayAsync(ct);
        HashSet<(Guid LocationId, Guid ProductId)> ordered = [.. bodies
            .Select(body => JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)!)
            .SelectMany(order => order.Lines.Select(line => (order.LocationId, line.ProductId)))];
        return [.. low.Where(line => !ordered.Contains((line.LocationId, line.ProductId)))
            .Select(line => new SnapshotLastCallLowLine(line.LocationId, line.CallId, line.CalledOn, line.ProductId))
            .Distinct()
            .OrderBy(line => line.LocationId).ThenBy(line => line.ProductId)];
    }

    // Each Location's last Stock Check: its newest In-person Call with stock entries that isn't a follow-up, whoever recorded it,
    // joined by the products on its follow-ups and theirs, at the same Location (T-5.7.1 D5). A follow-up never becomes the last
    // check itself. Received Calls never change and a Call's entries are stored with it, so a plain read sees whole Stock Checks.
    private async Task<SnapshotStockCheckLine[]> ReadLastStockChecksAsync(HashSet<Guid> shops, HashSet<Guid> included,
        CancellationToken ct)
    {
        Guid[] callIds = await LatestStockChecks.CallIdsAsync(ordering, ct, [.. shops]);
        var lines = await (from entry in ordering.CallStockEntries.AsNoTracking()
                           where callIds.Contains(entry.CallId)
                           join call in ordering.Calls on entry.CallId equals call.Id
                           select new { call.LocationId, entry.ProductId }).ToArrayAsync(ct);
        return [.. lines.Where(line => included.Contains(line.ProductId))
            .Select(line => new SnapshotStockCheckLine(line.LocationId, line.ProductId))
            .Distinct()
            .OrderBy(line => line.LocationId).ThenBy(line => line.ProductId)];
    }

    // The products on each Location's most recent Accepted Orders, once per Location. Pending orders never count.
    private async Task<SnapshotRecentOrderLine[]> ReadRecentOrdersAsync(HashSet<Guid> shops, HashSet<Guid> included,
        CancellationToken ct)
    {
        if (shops.Count == 0) return [];
        int count = options.Value.SuggestedListOrderCount;
        string locations = JsonSerializer.Serialize(shops);
        string accepted = nameof(OrderLifecycleStatus.Accepted);
        // Each Location's `count` newest Accepted orders (by date taken, then received, then id), read with their received bodies.
        // TOP per Location seeks the (LocationId, Status, TakenOn, ReceivedUtc) index backwards, so the work stays bounded by the
        // Suggested List's order count however many orders a Location has.
        RecentOrder[] received = await ordering.Database.SqlQuery<RecentOrder>($"""
            SELECT [o].[Id], [o].[TakenOn], [o].[ReceivedUtc], [w].[Body]
            FROM OPENJSON({locations}) WITH ([LocationId] uniqueidentifier '$') AS [l]
            CROSS APPLY (
                SELECT TOP ({count}) [x].[Id], [x].[TakenOn], [x].[ReceivedUtc]
                FROM [Orders] AS [x]
                WHERE [x].[LocationId] = [l].[LocationId] AND [x].[Status] = {accepted}
                ORDER BY [x].[TakenOn] DESC, [x].[ReceivedUtc] DESC, [x].[Id] DESC) AS [o]
            INNER JOIN [ReceivedWork] AS [w] ON [w].[Id] = [o].[Id]
            """).ToArrayAsync(ct);
        // An order's lines stay in its received body, as accepted from the tablet. Newest first (by date taken, then received), so
        // each product's quantities (1.5, T-5.1.6) list the most recent order first.
        var lines = received.OrderByDescending(order => order.TakenOn).ThenByDescending(order => order.ReceivedUtc)
            .ThenByDescending(order => order.Id)
            .Select(order => JsonSerializer.Deserialize(order.Body, OrderJsonContext.Default.TabletOrder)!)
            .SelectMany(order => order.Lines
                .GroupBy(line => (line.ProductId, line.Unit))
                .Select(same => (order.LocationId, same.Key.ProductId, Quantity: new SnapshotOrderedQuantity(same.Sum(line => line.Quantity), same.Key.Unit))))
            .Where(line => shops.Contains(line.LocationId) && included.Contains(line.ProductId));
        return [.. lines.GroupBy(line => (line.LocationId, line.ProductId))
            .Select(product => new SnapshotRecentOrderLine(product.Key.LocationId, product.Key.ProductId,
                [.. product.Select(line => line.Quantity)]))
            .OrderBy(line => line.LocationId).ThenBy(line => line.ProductId)];
    }

    private sealed class RecentOrder
    {
        public Guid Id { get; init; }
        public DateOnly TakenOn { get; init; }
        public DateTimeOffset ReceivedUtc { get; init; }
        public string Body { get; init; } = "";
    }

    private Task<SnapshotLocation[]> ReadLocationsAsync(string repSubject, CancellationToken ct) =>
        GeographyTransactions.RunAsync(directory, async () =>
        {
            var paths = await ownership.PathsUnderRep(repSubject).ToArrayAsync(ct);
            if (paths.Length == 0) return Array.Empty<SnapshotLocation>();
            var resolver = new EffectiveOwnerResolver(await ownership.AssignmentsOn(paths).ToArrayAsync(ct));
            Guid[] assigned = paths.Where(path => resolver.Resolve(path)?.RepSubject == repSubject)
                .Select(path => path.LocationId).ToArray();
            var rows = await (from location in directory.Locations.AsNoTracking()
                              where assigned.Contains(location.Id)
                              join customer in directory.Customers on location.CustomerId equals customer.Id
                              join town in directory.Towns on location.TownId equals town.Id
                              join county in directory.Counties on town.CountyId equals county.Id
                              select new
                              {
                                  location.Id, location.Name, location.CustomerId, CustomerName = customer.Name,
                                  Town = new SnapshotTown(town.Id, town.Name, county.Name), location.Eircode,
                                  location.MainContactId, location.RetiredMainContactId
                              }).ToArrayAsync(ct);
            Guid[] mainIds = rows.Where(row => row.MainContactId != null).Select(row => row.MainContactId!.Value)
                .Distinct().ToArray();
            // Preserve the active-only MainContact field for older apps. The optional 1.2 field
            // carries the outgoing identity/status without presenting that person as an active Main.
            var contacts = await (from contact in directory.Contacts.AsNoTracking()
                                  where mainIds.Contains(contact.Id) && contact.Status == ContactStatus.Active
                                  join type in directory.ContactTypes on contact.ContactTypeId equals type.Id
                                  select new SnapshotContact(contact.Id, contact.Name, type.Name, contact.Phone, contact.Email))
                .ToDictionaryAsync(contact => contact.Id, ct);
            Guid[] retiredIds = rows.Where(row => row.RetiredMainContactId != null)
                .Select(row => row.RetiredMainContactId!.Value).Distinct().ToArray();
            var replacements = await directory.Contacts.AsNoTracking()
                .Where(contact => retiredIds.Contains(contact.Id))
                .Select(contact => new SnapshotMainContactReplacement(contact.Id, contact.Name, contact.Status == ContactStatus.Inactive))
                .ToDictionaryAsync(contact => contact.ContactId, ct);
            return rows.Select(row => new SnapshotLocation(row.Id, row.Name, row.CustomerId, row.CustomerName, row.Town,
                    row.Eircode, row.MainContactId is Guid main ? contacts.GetValueOrDefault(main) : null,
                    row.RetiredMainContactId is Guid retired ? replacements[retired] : null))
                .OrderBy(location => location.Name, StringComparer.OrdinalIgnoreCase).ThenBy(location => location.Id)
                .ToArray();
        }, ct);

    private Task<(SnapshotCategory[], SnapshotProduct[], SnapshotBasePrice[], SnapshotProductAttribute[])> ReadCatalogueAsync(
        string repSubject, DateOnly buildDate, CancellationToken ct) =>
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
}
