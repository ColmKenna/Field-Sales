using System.Globalization;
using FieldSales.Catalogue.Contracts;
using FieldSales.Pricing;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core;

public static class TabletAvailability
{
    public static Orderability For(SnapshotProduct product) =>
        ProductOrderability.Of(new(product.AvailabilityState, product.ExpectedBack));

    public static DateOnly? AsOf(DateTimeOffset completed, DateTimeOffset now)
    {
        DateOnly day = BusinessCalendar.Today(completed);
        return day < BusinessCalendar.Today(now) ? day : null;
    }

    public static string? Label(Orderability? availability, DateOnly? asOf = null, bool captured = false)
    {
        if (availability is not { IsOrderable: false }) return null;
        string reason = captured ? "Unavailable since you added it — will still be sent" : availability.Reason switch
        {
            NotOrderableReason.Retired => "Unavailable — retired",
            NotOrderableReason.TemporarilyUnavailable when availability.ExpectedBack is { } date =>
                "Back in stock around " + date.ToString("d MMM", CultureInfo.InvariantCulture),
            NotOrderableReason.TemporarilyUnavailable => "Temporarily out of stock",
            _ => "Unavailable"
        };
        return asOf is { } day ? $"{reason} (as of {day.ToString("ddd d MMM", CultureInfo.InvariantCulture)})" : reason;
    }
}
