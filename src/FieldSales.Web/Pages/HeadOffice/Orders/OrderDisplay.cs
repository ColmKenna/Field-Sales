using System.Globalization;
using FieldSales.Ordering.Contracts;
using FieldSales.Pricing;

namespace FieldSales.Web.Pages.HeadOffice.Orders;

/// <summary>How the order views read money, times and status: euro amounts, Dublin times and a cut-off as "4pm".</summary>
public static class OrderDisplay
{
    private static readonly CultureInfo Euro = CultureInfo.GetCultureInfo("en-IE");

    public static string Money(decimal amount) => amount.ToString("C2", Euro);

    public static string Hour(TimeOnly time) => time.Minute == 0
        ? $"{(time.Hour % 12 == 0 ? 12 : time.Hour % 12)}{(time.Hour < 12 ? "am" : "pm")}"
        : $"{(time.Hour % 12 == 0 ? 12 : time.Hour % 12)}:{time.Minute:00}{(time.Hour < 12 ? "am" : "pm")}";

    public static DateTime Dublin(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, BusinessCalendar.TimeZone).DateTime;

    public static string Day(DateOnly day) => day.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    public static string Time(DateTimeOffset instant) => Dublin(instant).ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string DayAndTime(DateTimeOffset instant) => Dublin(instant).ToString("d MMM HH:mm", CultureInfo.InvariantCulture);

    /// <summary>How long an order has been held, as H-06 reads it: "2d 3h", "2d", "5h" or "35m" (at least "1m").</summary>
    public static string HeldFor(TimeSpan held)
    {
        if (held.TotalDays >= 1) return held.Hours == 0 ? $"{(int)held.TotalDays}d" : $"{(int)held.TotalDays}d {held.Hours}h";
        if (held.TotalHours >= 1) return $"{(int)held.TotalHours}h";
        return $"{Math.Max(1, (int)held.TotalMinutes)}m";
    }

    /// <summary>"Pending - 4pm" while a Pending order has its cut-off, otherwise the status itself.</summary>
    public static string Status(string status, DateTimeOffset? dueUtc) =>
        status == OrderViewContract.Pending && dueUtc is DateTimeOffset due
            ? $"Pending - {Hour(TimeOnly.FromDateTime(Dublin(due)))}"
            : status;

    /// <summary>What has gone of a line and what is left, as H-02 reads it (T-7.3.1): "24 sent 12 Oct, 12 outstanding", "24 sent
    /// 12 Oct · 12 sent 19 Oct" once nothing is left, or "36 outstanding" before anything is sent.</summary>
    public static string Despatched(IReadOnlyList<OrderLineSent> sent, decimal outstanding)
    {
        if (sent.Count == 0) return $"{Number(outstanding)} outstanding";
        string history = SentHistory(sent);
        return outstanding > 0 ? $"{history}, {Number(outstanding)} outstanding" : history;
    }

    /// <summary>A line removed at acceptance, in place of its price and amount (WI-080 D6): "Not supplied — no longer available.
    /// Removed automatically."</summary>
    public static string NotSupplied(string reason) => $"Not supplied — {reason}. Removed automatically.";

    /// <summary>Each despatch of a line in date order: "24 sent 12 Oct · 12 sent 19 Oct".</summary>
    public static string SentHistory(IReadOnlyList<OrderLineSent> sent) =>
        string.Join(" · ", sent.Select(entry => $"{Number(entry.Quantity)} sent {entry.On.ToString("d MMM", CultureInfo.InvariantCulture)}"));

    /// <summary>An Accepted order with what has gone of it (T-7.3.1, WI-072 Q1): "Accepted — partly sent", "Accepted — all sent",
    /// or "Accepted" while nothing has been sent.</summary>
    public static string Fulfilment(string? fulfilment) => fulfilment switch
    {
        OrderViewContract.PartlySent => "Accepted — partly sent",
        OrderViewContract.AllSent => "Accepted — all sent",
        _ => "Accepted"
    };

    /// <summary>A quantity without trailing zeros: 36, 1.5.</summary>
    public static string Number(decimal quantity) => quantity.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>A quantity as captured, with its unit unless it is counted in each.</summary>
    public static string Quantity(decimal quantity, string unit) =>
        quantity.ToString("G29", CultureInfo.InvariantCulture) + (string.Equals(unit, "Each", StringComparison.OrdinalIgnoreCase) ? "" : " " + unit);
}