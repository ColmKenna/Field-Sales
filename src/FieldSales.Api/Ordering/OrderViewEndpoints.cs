using System.Text.Json;
using FieldSales.Api.Directory;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>Head office's read-only order views (T-7.1.2): the H-31 order list for a business day and the H-02 order record.
/// Head Office Users only. Nothing here changes an order.</summary>
public static class OrderViewEndpoints
{
    public static void MapOrderViewEndpoints(this WebApplication app)
    {
        RouteGroupBuilder orders = app.MapGroup(OrderViewContract.OrdersPath).RequireAuthorization(OrderReleaseEndpoints.Policy);
        orders.MapGet("/", ListAsync);
        orders.MapGet("/{id:guid}", ReadAsync);
    }

    /// <summary>The orders of one business day, newest first. An order belongs to the day of its cut-off, or to the day it was
    /// received while it has none (WI-069 D2). With no date it is today; with no status it is Pending (H31.1).</summary>
    private static async Task<IResult> ListAsync(DateOnly? date, string? status, Guid? location, string? rep, string? q, int? page,
        OrderingDbContext db, DirectoryDbContext directory, OrderCutOffSchedule schedule, TimeProvider clock, HttpContext http,
        IStaffDirectory staff, ILogger<OrderListItem> logger, CancellationToken cancellationToken)
    {
        string? chosenStatus = ReadStatus(status);
        string search = q?.Trim() ?? "";
        if (chosenStatus is null || search.Length > OrderViewContract.MaximumSearchLength)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [chosenStatus is null ? "status" : "q"] = [chosenStatus is null
                    ? "Choose Pending, Accepted or All."
                    : $"Search with at most {OrderViewContract.MaximumSearchLength} characters."]
            });

        TimeZoneInfo zone = schedule.TimeZone;
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        DateOnly day = date ?? today;
        DateTimeOffset start = Midnight(day, zone), end = Midnight(day.AddDays(1), zone);
        IQueryable<ReceivedOrder> orders = db.Orders.AsNoTracking()
            .Where(order => (order.DueUtc ?? order.ReceivedUtc) >= start && (order.DueUtc ?? order.ReceivedUtc) < end);

        // The day's Locations and reps name the filter choices, every row and the Locations a search can match.
        var present = await orders.Select(order => new { order.LocationId, order.CapturingRep }).Distinct().ToArrayAsync(cancellationToken);
        IReadOnlyDictionary<Guid, string> locations = await LocationNamesAsync(directory, [.. present.Select(item => item.LocationId)], cancellationToken);
        IReadOnlyDictionary<string, string>? reps = await RepNamesAsync(http, staff, [.. present.Select(item => item.CapturingRep)], logger, cancellationToken);
        if (reps is null) return RepNamesUnavailable();

        if (location is Guid chosenLocation) orders = orders.Where(order => order.LocationId == chosenLocation);
        if (!string.IsNullOrEmpty(rep)) orders = orders.Where(order => order.CapturingRep == rep);
        if (search.Length != 0)
        {
            Guid[] named = [.. locations.Where(pair => pair.Value.Contains(search, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key)];
            string? prefix = ReferencePrefix(search);
            orders = orders.Where(order => named.Contains(order.LocationId) || (prefix != null && order.Id.ToString().StartsWith(prefix)));
        }

        var counts = await orders.GroupBy(order => order.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() }).ToArrayAsync(cancellationToken);
        int dayOrders = counts.Sum(item => item.Count);
        int dayPending = counts.Where(item => item.Status == OrderLifecycleStatus.Pending).Sum(item => item.Count);
        if (chosenStatus != OrderViewContract.All)
        {
            OrderLifecycleStatus only = Enum.Parse<OrderLifecycleStatus>(chosenStatus);
            orders = orders.Where(order => order.Status == only);
        }
        int matching = chosenStatus switch
        {
            OrderViewContract.All => dayOrders,
            OrderViewContract.Pending => dayPending,
            _ => dayOrders - dayPending
        };

        int pageNumber = Math.Clamp(page ?? 1, 1, int.MaxValue / OrderViewContract.PageSize);
        var rows = await orders.OrderByDescending(order => order.ReceivedUtc).ThenBy(order => order.Id)
            .Skip((pageNumber - 1) * OrderViewContract.PageSize).Take(OrderViewContract.PageSize)
            .Select(order => new { order.Id, order.LocationId, order.CapturingRep, order.Status, order.DueUtc })
            .ToArrayAsync(cancellationToken);
        Guid[] ids = [.. rows.Select(row => row.Id)];
        Dictionary<Guid, decimal> values = (await db.ReceivedWork.AsNoTracking().Where(work => ids.Contains(work.Id))
                .Select(work => new { work.Id, work.Body }).ToArrayAsync(cancellationToken))
            .ToDictionary(work => work.Id, work => Total(Lines(work.Body)));

        OrderListItem[] items = [.. rows.Select(row => new OrderListItem(row.Id, OrderViewContract.Reference(row.Id),
            LocationName(locations, row.LocationId), reps.GetValueOrDefault(row.CapturingRep, row.CapturingRep), row.Status.ToString(),
            row.DueUtc, values.GetValueOrDefault(row.Id)))];
        OrderListChoice[] locationChoices = [.. locations.OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new OrderListChoice(pair.Key.ToString(), pair.Value))];
        OrderListChoice[] repChoices = [.. reps.OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new OrderListChoice(pair.Key, pair.Value))];
        TimeOnly? cutOff = schedule.Days.TryGetValue(day.DayOfWeek, out TimeOnly time) ? time : null;
        return Results.Ok(new OrderListPage(day, today, chosenStatus, pageNumber, matching, items, dayOrders, dayPending, cutOff,
            locationChoices, repChoices));
    }

    /// <summary>The order record (H-02): who captured it, when it was received and accepted, its notes, its lines as captured
    /// and both totals. Annotations arrive with T-7.4.1 and removed lines with E8, so until then the notes are empty and the
    /// accepted total is the captured one.</summary>
    private static async Task<IResult> ReadAsync(Guid id, OrderingDbContext db, DirectoryDbContext directory, HttpContext http,
        IStaffDirectory staff, ILogger<OrderListItem> logger, CancellationToken cancellationToken)
    {
        var order = await db.Orders.AsNoTracking().Where(item => item.Id == id)
            .Join(db.ReceivedWork, item => item.Id, work => work.Id, (item, work) => new
            {
                item.LocationId, item.CapturingRep, item.TakenOn, item.ReceivedUtc, item.Status, item.DueUtc, item.AcceptedUtc, work.Body
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null) return Results.NotFound();

        IReadOnlyDictionary<Guid, string> locations = await LocationNamesAsync(directory, [order.LocationId], cancellationToken);
        IReadOnlyDictionary<string, string>? reps = await RepNamesAsync(http, staff, [order.CapturingRep], logger, cancellationToken);
        if (reps is null) return RepNamesUnavailable();

        OrderRecordLine[] lines = [.. Lines(order.Body).Select(line => new OrderRecordLine(line.ProductCode, line.ProductName,
            line.Quantity, line.Unit, line.Price.Amount, line.Price.Label, Amount(line)))];
        decimal total = lines.Sum(line => line.Amount);
        return Results.Ok(new OrderRecord(id, OrderViewContract.Reference(id), LocationName(locations, order.LocationId),
            reps.GetValueOrDefault(order.CapturingRep, order.CapturingRep), order.TakenOn, order.ReceivedUtc, order.Status.ToString(),
            order.DueUtc, order.AcceptedUtc, [], lines, total, order.Status == OrderLifecycleStatus.Accepted ? total : null));
    }

    private static string? ReadStatus(string? status) => string.IsNullOrWhiteSpace(status)
        ? OrderViewContract.Pending
        : new[] { OrderViewContract.Pending, OrderViewContract.Accepted, OrderViewContract.All }
            .FirstOrDefault(known => string.Equals(known, status.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The start of <paramref name="day"/> in the business time zone, in UTC.</summary>
    private static DateTimeOffset Midnight(DateOnly day, TimeZoneInfo zone)
    {
        DateTime local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>The start of an order id that the search text names as a reference, such as "O-1A2B" or "1a2b3c4d"; empty when
    /// the text isn't one.</summary>
    private static string? ReferencePrefix(string search)
    {
        string text = search.StartsWith("O-", StringComparison.OrdinalIgnoreCase) ? search[2..] : search;
        return text.Length is > 0 and <= 8 && text.All(Uri.IsHexDigit) ? text.ToUpperInvariant() : null;
    }

    private static IReadOnlyList<OrderLine> Lines(string body) =>
        JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)?.Lines ?? [];

    private static decimal Amount(OrderLine line) => Math.Round(line.Quantity * line.Price.Amount, 2, MidpointRounding.AwayFromZero);

    private static decimal Total(IReadOnlyList<OrderLine> lines) => lines.Sum(Amount);

    /// <summary>Each Location as "name, town".</summary>
    private static async Task<IReadOnlyDictionary<Guid, string>> LocationNamesAsync(DirectoryDbContext directory, Guid[] ids,
        CancellationToken cancellationToken) =>
        await directory.Locations.AsNoTracking().Where(item => ids.Contains(item.Id))
            .Join(directory.Towns, item => item.TownId, town => town.Id, (item, town) => new { item.Id, item.Name, Town = town.Name })
            .ToDictionaryAsync(item => item.Id, item => $"{item.Name}, {item.Town}", cancellationToken);

    private static string LocationName(IReadOnlyDictionary<Guid, string> locations, Guid id) =>
        locations.GetValueOrDefault(id, "Unknown Location");

    /// <summary>Each rep's display name from the staff directory, read with the caller's token; a rep the directory doesn't
    /// know reads as their subject. Empty when the directory can't be read.</summary>
    private static async Task<IReadOnlyDictionary<string, string>?> RepNamesAsync(HttpContext http, IStaffDirectory staff,
        string[] subjects, ILogger logger, CancellationToken cancellationToken)
    {
        string[] valid = [.. subjects.Where(StaffDirectoryContract.ValidSubject).Distinct(StringComparer.Ordinal)];
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        if (valid.Length == 0) return names;
        string authorization = http.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            foreach (string[] batch in valid.Chunk(StaffDirectoryContract.MaximumSubjects))
                foreach (var entry in StaffDirectoryContract.Validate(
                             await staff.LookupAsync(authorization["Bearer ".Length..].Trim(), batch, cancellationToken)).Values)
                    names[entry.Subject] = entry.DisplayName;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested) // A timeout is an outage.
        {
            logger.LogWarning(exception, "Rep names could not be read from the staff directory.");
            return null;
        }
        foreach (string subject in valid) names.TryAdd(subject, subject);
        return names;
    }

    private static IResult RepNamesUnavailable() =>
        Results.Problem("Rep names could not be read. Try again shortly.", statusCode: StatusCodes.Status503ServiceUnavailable);
}
