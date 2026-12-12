using System.Globalization;
using System.Text.Json.Serialization;

namespace FieldSales.Catalogue.Contracts;

/// <summary>The availability head office sets on a product (Range Lifecycle glossary, "Product Availability State"). WI-076 offers
/// Active and Temporarily Unavailable; Unavailable (direct retirement) comes with WI-077, Discontinuing and Run-out with E10.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProductAvailabilityState>))]
public enum ProductAvailabilityState { Active, Discontinuing, RunOut, TemporarilyUnavailable, Unavailable }

/// <summary>Where the product stands in its Ranges (E9). Until Ranges exist every product is Unranged, which is orderable.</summary>
public enum RangeStanding { Unranged, InActiveRange, EveryRangeArchived }

/// <summary>Why a product can't be ordered.</summary>
public enum NotOrderableReason { TemporarilyUnavailable, Retired, NoActiveRange, RunOutExhausted }

/// <summary>What an orderable product carries with it: nothing, "being discontinued", or "limited stock, not guaranteed".</summary>
public enum OrderCaveat { None, Discontinuing, LimitedStock }

/// <summary>Everything the Availability Rule looks at. Callers fill what they know: <see cref="Ranges"/> comes with E9 and
/// <see cref="RunOutRemaining"/> (which can be negative when oversold offline) with E10; their defaults change nothing.</summary>
public sealed record ProductAvailabilityFacts(ProductAvailabilityState State, DateOnly? ExpectedBack = null,
    RangeStanding Ranges = RangeStanding.Unranged, decimal? RunOutRemaining = null);

/// <summary>Whether the product can be ordered now and, if not, why; an orderable one may carry a caveat.</summary>
public sealed record Orderability(bool IsOrderable, NotOrderableReason? Reason, OrderCaveat Caveat, DateOnly? ExpectedBack = null,
    decimal? RunOutRemaining = null)
{
    public static Orderability Orderable(OrderCaveat caveat = OrderCaveat.None, decimal? remaining = null) => new(true, null, caveat, null, remaining);
    public static Orderability NotOrderable(NotOrderableReason reason, DateOnly? expectedBack = null) => new(false, reason, OrderCaveat.None, expectedBack);
}

/// <summary>The one answer to "is this product orderable, and why not?" for every surface (T-8.1.1). The Availability Rule:
/// a product is Unavailable if it is directly Unavailable, if it belongs to Ranges and every one is Archived, or if it is in
/// Run-out with Remaining at zero or below; it is not orderable while Temporarily Unavailable; otherwise it is orderable in its
/// own state. "Gone for good" outranks "coming back", so a customer is never told to wait for a product that won't return.</summary>
public static class ProductOrderability
{
    public static Orderability Of(ProductAvailabilityFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.State == ProductAvailabilityState.Unavailable) return Orderability.NotOrderable(NotOrderableReason.Retired);
        if (facts.Ranges == RangeStanding.EveryRangeArchived) return Orderability.NotOrderable(NotOrderableReason.NoActiveRange);
        return facts.State switch
        {
            ProductAvailabilityState.RunOut when facts.RunOutRemaining is not > 0 => Orderability.NotOrderable(NotOrderableReason.RunOutExhausted),
            ProductAvailabilityState.RunOut => Orderability.Orderable(OrderCaveat.LimitedStock, facts.RunOutRemaining),
            ProductAvailabilityState.TemporarilyUnavailable =>
                Orderability.NotOrderable(NotOrderableReason.TemporarilyUnavailable, facts.ExpectedBack),
            ProductAvailabilityState.Discontinuing => Orderability.Orderable(OrderCaveat.Discontinuing),
            _ => Orderability.Orderable()
        };
    }
}

/// <summary>The availability label in words (conventions §2), as head office sees it on the record and in search. Active has no
/// label. The year is added only when Expected Back isn't in <c>today</c>'s year (WI-076 D2). A passed date is shown as entered
/// (MI-14).</summary>
public static class ProductAvailabilityText
{
    public const string Active = "Active";
    public const string TemporarilyOutOfStock = "Temporarily out of stock";
    public const string Retired = "Unavailable - retired";
    public const string NoActiveRange = "Unavailable - no longer in an active range";
    public const string Discontinuing = "Being discontinued";
    public const string LimitedStock = "Limited stock, no restock";

    public static string BackAround(DateOnly expectedBack, DateOnly today) =>
        "Back in stock around " + expectedBack.ToString(expectedBack.Year == today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);

    public static string Label(Orderability orderability, DateOnly today) => orderability switch
    {
        { Reason: NotOrderableReason.TemporarilyUnavailable, ExpectedBack: { } back } => BackAround(back, today),
        { Reason: NotOrderableReason.TemporarilyUnavailable } => TemporarilyOutOfStock,
        { Reason: NotOrderableReason.Retired or NotOrderableReason.RunOutExhausted } => Retired,
        { Reason: NotOrderableReason.NoActiveRange } => NoActiveRange,
        { Caveat: OrderCaveat.Discontinuing } => Discontinuing,
        { Caveat: OrderCaveat.LimitedStock, RunOutRemaining: { } left } =>
            $"{LimitedStock} - about {left.ToString("0.###", CultureInfo.InvariantCulture)} left",
        _ => Active
    };
}

/// <summary>The product's availability on its record (WI-076): the state, its Expected Back, whether it can be ordered, its label,
/// and when and by whom it last changed (the changer's name from the staff directory, or their subject).</summary>
public sealed record ProductAvailabilityItem(ProductAvailabilityState State, DateOnly? ExpectedBack, bool IsOrderable, string Label,
    DateTimeOffset? ChangedUtc = null, string? ChangedBy = null);

/// <summary>Sets a product's availability. <see cref="CurrentState"/> and <see cref="CurrentExpectedBack"/> are what the panel showed
/// when it was opened; a save is refused when the availability changed since (WI-076 D8).</summary>
public sealed record SetProductAvailabilityRequest(ProductAvailabilityState? State, DateOnly? ExpectedBack,
    ProductAvailabilityState? CurrentState, DateOnly? CurrentExpectedBack);

public sealed record RetirementPreview(int StockedLocations, int RecentOrders, int OpenOrders, int WindowDays, string PreviewProof);
public sealed record ConfirmRetirementRequest(string PreviewProof, bool Confirmed);
