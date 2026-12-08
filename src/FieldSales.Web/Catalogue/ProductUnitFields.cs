using System.Globalization;

namespace FieldSales.Web.Catalogue;

public sealed record ProductUnitFields(string Unit, decimal? QuantityStep, decimal? MinimumQuantity,
    decimal? PriceAmount, string? OriginalUnit = null, IReadOnlyList<ProductOrderUnit>? OrderUnits = null)
{
    public string FormattedPrice => PriceAmount is not decimal amount ? string.Empty
        : amount % 0.01m == 0 ? amount.ToString("C2", CultureInfo.GetCultureInfo("en-IE"))
        : "€" + amount.ToString("G29", CultureInfo.InvariantCulture);
    public bool PriceBasisChanged => OriginalUnit is not null && OriginalUnit != Unit;

    /// <summary>Whether these orders are mentioned before saving (WI-068 D3): only while the unit is being changed, and only orders
    /// taken in a unit other than the one chosen.</summary>
    public bool ShowsOrders(ProductOrderUnit orders) => PriceBasisChanged && orders.Unit != Unit;

    /// <summary>"12 orders reference this product as Each — they are unchanged" (PRD-US-003 S5).</summary>
    public static string OrdersUnchanged(ProductOrderUnit orders) => orders.Orders == 1
        ? $"1 order references this product as {orders.Unit} — it is unchanged"
        : string.Create(CultureInfo.InvariantCulture, $"{orders.Orders} orders reference this product as {orders.Unit} — they are unchanged");
}
