namespace FieldSales.Api.Ordering;

/// <summary>Whether orders are accepted automatically at the cut-off, from the <c>OrderAcceptance</c> configuration
/// section (T-7.1.1).</summary>
/// <remarks>Off as shipped: Operations switches it on after reviewing the Pending backlog. While it is off, received orders
/// get no cut-off, and the first run after it is switched on gives them the next one.</remarks>
public sealed class OrderAcceptanceOptions
{
    public const string Section = "OrderAcceptance";

    public bool Enabled { get; set; }
}
