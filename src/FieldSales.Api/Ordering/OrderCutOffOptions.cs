using System.Globalization;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Ordering;

/// <summary>The company's order cut-off for each day of the week, from the <c>OrderCutOff</c> configuration section
/// (T-7.1.1, BR-NEW-009 rule 4).</summary>
/// <remarks>Operations owns this server setting until a settings screen is chosen (MI-05). A day with no entry, or an
/// empty one, has no cut-off; an empty entry lets an environment remove a day the base file sets.</remarks>
public sealed class OrderCutOffOptions
{
    public const string Section = "OrderCutOff";

    /// <summary>The IANA time zone the cut-off times are read in, such as <c>Europe/Dublin</c>.</summary>
    public string TimeZone { get; set; } = "";

    /// <summary>Each day's cut-off as <c>HH:mm</c>, keyed by the English day name.</summary>
    public Dictionary<string, string> Days { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A validated weekly cut-off schedule: the business time zone and the days that have a cut-off.</summary>
public sealed record OrderCutOffSchedule(TimeZoneInfo TimeZone, IReadOnlyDictionary<DayOfWeek, TimeOnly> Days)
{
    /// <summary>Reads the configured schedule, or says everything wrong with it.</summary>
    public static OrderCutOffSchedule? From(OrderCutOffOptions options, out IReadOnlyList<string> problems)
    {
        List<string> found = [];
        TimeZoneInfo? zone = FindZone(options.TimeZone, found);
        Dictionary<DayOfWeek, TimeOnly> days = [];
        foreach ((string name, string? value) in options.Days)
        {
            if (!TryReadDay(name, out DayOfWeek day))
                found.Add($"{Key(name)} is not a day of the week; use its English name, such as Monday.");
            else if (string.IsNullOrWhiteSpace(value))
                continue;
            else if (TimeOnly.TryParseExact(value.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time))
                days[day] = time;
            else
                found.Add($"{Key(name)} must be a time of day as HH:mm, such as 16:00, or empty for no cut-off.");
        }
        if (found.Count == 0 && days.Count == 0)
            found.Add($"{OrderCutOffOptions.Section}:Days must give at least one day a cut-off, or orders would never be accepted.");

        problems = found;
        return found.Count == 0 ? new OrderCutOffSchedule(zone!, days) : null;
    }

    private static TimeZoneInfo? FindZone(string id, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            problems.Add($"{OrderCutOffOptions.Section}:TimeZone is required, such as Europe/Dublin.");
            return null;
        }
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            problems.Add($"{OrderCutOffOptions.Section}:TimeZone '{id}' is not a time zone this server knows.");
            return null;
        }
    }

    // Names only: Enum.TryParse would also accept "1" or "Monday, Friday".
    private static bool TryReadDay(string name, out DayOfWeek day)
    {
        foreach (DayOfWeek candidate in Enum.GetValues<DayOfWeek>())
            if (string.Equals(name.Trim(), candidate.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                day = candidate;
                return true;
            }
        day = default;
        return false;
    }

    private static string Key(string day) => $"{OrderCutOffOptions.Section}:Days:{day}";
}

/// <summary>Stops the API starting with a cut-off schedule that can't be read.</summary>
public sealed class OrderCutOffOptionsValidator : IValidateOptions<OrderCutOffOptions>
{
    public ValidateOptionsResult Validate(string? name, OrderCutOffOptions options) =>
        OrderCutOffSchedule.From(options, out IReadOnlyList<string> problems) is null
            ? ValidateOptionsResult.Fail(problems)
            : ValidateOptionsResult.Success;
}
