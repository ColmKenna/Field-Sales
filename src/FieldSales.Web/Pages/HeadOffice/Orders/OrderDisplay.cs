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

    /// <summary>"Pending - 4pm" while a Pending order has its cut-off, otherwise the status itself.</summary>
    public static string Status(string status, DateTimeOffset? dueUtc) =>
        status == OrderViewContract.Pending && dueUtc is DateTimeOffset due
            ? $"Pending - {Hour(TimeOnly.FromDateTime(Dublin(due)))}"
            : status;

    /// <summary>A quantity as captured, with its unit unless it is counted in each.</summary>
    public static string Quantity(decimal quantity, string unit) =>
        quantity.ToString("G29", CultureInfo.InvariantCulture) + (string.Equals(unit, "Each", StringComparison.OrdinalIgnoreCase) ? "" : " " + unit);
}