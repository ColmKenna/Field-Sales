using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core;

/// <summary>Single source of truth for snapshot family names, minor-version thresholds, and manifest count checks.</summary>
internal static class SnapshotFamilies
{
    private readonly record struct FamilyRule(string Name, int MinMinor, Func<SnapshotCounts, int> DeclaredCount);

    // Each family enters at its introducing minor version and remains required for all later minor versions.
    private static readonly FamilyRule[] Rules =
    [
        new("locations", 0, counts => counts.Locations),
        new("categories", 0, counts => counts.Categories),
        new("products", 0, counts => counts.Products),
        new("basePrices", 0, counts => counts.BasePrices),
        new("productAttributes", 1, counts => counts.ProductAttributes),
        // 1.3 (T-5.4.1): stock history lines.
        new("lastStockCheckLines", 3, counts => counts.LastStockCheckLines),
        new("recentOrderLines", 3, counts => counts.RecentOrderLines),
        // 1.4 (T-5.1.5): last Call gaps.
        new("lastCallLowLines", 4, counts => counts.LastCallLowLines),
        // 1.6 (T-6.4.2): what the tablet prices with.
        new("priceTiers", 6, counts => counts.PriceTiers),
        new("priceTierTerms", 6, counts => counts.PriceTierTerms),
        new("customerTiers", 6, counts => counts.CustomerTiers),
        new("quantityBreaks", 6, counts => counts.QuantityBreaks),
        // 1.7 (T-7.5.1): the status of the rep's own recent orders and their despatches.
        new("sentOrders", 7, counts => counts.SentOrders),
        new("orderDespatches", 7, counts => counts.OrderDespatches),
        // 1.9 (T-8.5.1): the lines removed from the rep's accepted orders.
        new("removedLines", 9, counts => counts.RemovedLines)
    ];

    private static readonly HashSet<string> KnownNames = new(Rules.Select(rule => rule.Name), StringComparer.Ordinal);

    internal static bool IsKnown(string name) => KnownNames.Contains(name);

    internal static Dictionary<string, int> CreateZeroCounts()
    {
        Dictionary<string, int> counts = new(Rules.Length, StringComparer.Ordinal);
        foreach (FamilyRule rule in Rules) counts[rule.Name] = 0;
        return counts;
    }

    internal static bool HasAllRequired(HashSet<string> seen, int minor)
    {
        foreach (FamilyRule rule in Rules)
        {
            if (minor >= rule.MinMinor && !seen.Contains(rule.Name))
                return false;
        }
        return true;
    }

    internal static bool HasValidCounts(SnapshotCounts? counts, int minor)
    {
        if (counts is null) return false;
        foreach (FamilyRule rule in Rules)
        {
            int count = rule.DeclaredCount(counts);
            if (count < 0 || (minor < rule.MinMinor && count != 0))
                return false;
        }
        return true;
    }

    internal static bool CountsMatch(SnapshotCounts declared, Dictionary<string, int> actual)
    {
        foreach (FamilyRule rule in Rules)
        {
            if (rule.DeclaredCount(declared) != actual[rule.Name])
                return false;
        }
        return true;
    }
}
