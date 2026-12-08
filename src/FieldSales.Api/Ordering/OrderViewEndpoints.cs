using System.Security.Claims;
using System.Text.Json;
using FieldSales.Api.Directory;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>Head office's order views (T-7.1.2): the H-31 order list for a business day and the H-02 order record, with the hand
/// decisions H-02 offers before the cut-off: Hold, Reject and Release (T-7.2.1), and the H-06 held orders list (T-7.2.2). Head
/// Office Users only.</summary>
public static partial class OrderViewEndpoints
{
    public static void MapOrderViewEndpoints(this WebApplication app)
    {
        RouteGroupBuilder orders = app.MapGroup(OrderViewContract.OrdersPath).RequireAuthorization(OrderReleaseEndpoints.Policy);
        orders.MapGet("/", ListAsync);
        orders.MapGet("/held", ListHeldAsync);
        orders.MapGet("/{id:guid}", ReadAsync);
        orders.MapPost("/{id:guid}/hold", HoldAsync);
        orders.MapPost("/{id:guid}/reject", RejectAsync);
        orders.MapPost("/{id:guid}/release", ReleaseAsync);
        orders.MapGet("/{id:guid}/despatch", ReadDespatchFormAsync);
        orders.MapPost("/{id:guid}/despatches", RecordDespatchAsync);
    }

    private static async Task<IResult> HoldAsync(Guid id, OrderHoldRequest? request, ClaimsPrincipal user, OrderDecisions decisions,
        CancellationToken cancellationToken) =>
        ReceivedOrder.TextProblem(request?.Note, ReceivedOrder.MaximumHoldNoteLength) is { } problem
            ? Invalid("note", $"The hold note {problem}")
            : Decided(await decisions.HoldAsync(id, request!.Note!, user.GetStaffSubject()!, cancellationToken), "held",
                "Only a Pending order can be held.");

    private static async Task<IResult> RejectAsync(Guid id, OrderRejectRequest? request, ClaimsPrincipal user, OrderDecisions decisions,
        CancellationToken cancellationToken) =>
        ReceivedOrder.TextProblem(request?.Reason, ReceivedOrder.MaximumRejectionReasonLength) is { } problem
            ? Invalid("reason", $"The reason {problem}")
            : Decided(await decisions.RejectAsync(id, request!.Reason!, user.GetStaffSubject()!, cancellationToken), "rejected",
                "Only a Pending or Held order can be rejected.");

    private static async Task<IResult> ReleaseAsync(Guid id, ClaimsPrincipal user, OrderDecisions decisions, CancellationToken cancellationToken) =>
        Decided(await decisions.ReleaseAsync(id, user.GetStaffSubject()!, cancellationToken), "released", "Only a Held order can be released.");

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Decided(OrderDecisionOutcome outcome, string action, string notAllowed) => outcome switch
    {
        OrderDecisionOutcome.Made => Results.NoContent(),
        OrderDecisionOutcome.Missing => Results.NotFound(),
        OrderDecisionOutcome.NotAllowed => Results.Problem(notAllowed, statusCode: StatusCodes.Status409Conflict),
        _ => Results.Problem($"The order changed before it could be {action}; it may have reached its cut-off. Reload it to see where it is.",
            statusCode: StatusCodes.Status409Conflict)
    };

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
                    ? "Choose Pending, Accepted, Held, Rejected or All."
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
        int Counted(OrderLifecycleStatus status) => counts.Where(item => item.Status == status).Sum(item => item.Count);
        int dayPending = Counted(OrderLifecycleStatus.Pending);
        int matching = dayOrders;
        if (chosenStatus != OrderViewContract.All)
        {
            OrderLifecycleStatus only = Enum.Parse<OrderLifecycleStatus>(chosenStatus);
            orders = orders.Where(order => order.Status == only);
            matching = Counted(only);
        }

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
            locationChoices, repChoices, Counted(OrderLifecycleStatus.Held)));
    }

    /// <summary>Every Held order, whatever its day, oldest hold first, so the longest-parked is seen first (H-06).</summary>
    private static async Task<IResult> ListHeldAsync(int? page, OrderingDbContext db, DirectoryDbContext directory, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        IQueryable<ReceivedOrder> held = db.Orders.AsNoTracking().Where(order => order.Status == OrderLifecycleStatus.Held);
        int total = await held.CountAsync(cancellationToken);
        int pageNumber = Math.Clamp(page ?? 1, 1, int.MaxValue / OrderViewContract.PageSize);
        var rows = await held.OrderBy(order => order.HeldUtc).ThenBy(order => order.Id)
            .Skip((pageNumber - 1) * OrderViewContract.PageSize).Take(OrderViewContract.PageSize)
            .Select(order => new { order.Id, order.LocationId, order.HoldNote, order.HeldUtc })
            .ToArrayAsync(cancellationToken);
        IReadOnlyDictionary<Guid, string> locations = rows.Length == 0 ? new Dictionary<Guid, string>()
            : await LocationNamesAsync(directory, [.. rows.Select(row => row.LocationId).Distinct()], cancellationToken);
        HeldOrderItem[] items = [.. rows.Select(row => new HeldOrderItem(row.Id, OrderViewContract.Reference(row.Id),
            LocationName(locations, row.LocationId), row.HoldNote!, row.HeldUtc!.Value))];
        return Results.Ok(new HeldOrderList(pageNumber, total, items, clock.GetUtcNow().ToUniversalTime()));
    }

    /// <summary>The order record (H-02): who captured it, when it was received and accepted, the notes recorded at its acceptance
    /// (T-7.4.1), its lines as captured and both totals. Removed lines arrive with E8, so until then the accepted total is the
    /// captured one.</summary>
    private static async Task<IResult> ReadAsync(Guid id, OrderingDbContext db, DirectoryDbContext directory, HttpContext http,
        IStaffDirectory staff, ILogger<OrderListItem> logger, CancellationToken cancellationToken)
    {
        var order = await db.Orders.AsNoTracking().Where(item => item.Id == id)
            .Join(db.ReceivedWork, item => item.Id, work => work.Id, (item, work) => new
            {
                item.LocationId, item.CapturingRep, item.TakenOn, item.ReceivedUtc, item.Status, item.DueUtc, item.AcceptedUtc,
                item.HoldNote, item.HeldBy, item.HeldUtc, item.RejectionReason, item.RejectedBy, item.RejectedUtc, work.Body
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null) return Results.NotFound();

        IReadOnlyDictionary<Guid, string> locations = await LocationNamesAsync(directory, [order.LocationId], cancellationToken);
        // Head office's own names, for who held or rejected the order, come from the same lookup.
        string[] people = [order.CapturingRep, .. new[] { order.HeldBy, order.RejectedBy }.OfType<string>()];
        IReadOnlyDictionary<string, string>? names = await RepNamesAsync(http, staff, people, logger, cancellationToken);
        if (names is null) return RepNamesUnavailable();
        string Name(string subject) => names.GetValueOrDefault(subject, subject);

        // What the warehouse has sent against an Accepted order's lines (T-7.3.1).
        OrderFulfilment? fulfilment = order.Status == OrderLifecycleStatus.Accepted
            ? OrderFulfilment.From(Lines(order.Body), await db.Despatches.AsNoTracking().Include(despatch => despatch.Lines)
                .Where(despatch => despatch.OrderId == id).ToArrayAsync(cancellationToken))
            : null;
        OrderRecordLine[] lines = [.. Lines(order.Body).Select((line, index) => new OrderRecordLine(line.ProductCode, line.ProductName,
            line.Quantity, line.Unit, line.Price.Amount, line.Price.Label, Amount(line),
            fulfilment is null ? null : Sent(fulfilment.Lines[index]), fulfilment?.Lines[index].Outstanding))];
        decimal total = lines.Sum(line => line.Amount);
        // The notes recorded at acceptance, most consequential first (T-7.4.1, H2.7).
        string[] notes = await db.OrderAnnotations.AsNoTracking().Where(note => note.OrderId == id).OrderBy(note => note.Position)
            .Select(note => note.Text).ToArrayAsync(cancellationToken);
        return Results.Ok(new OrderRecord(id, OrderViewContract.Reference(id), LocationName(locations, order.LocationId),
            Name(order.CapturingRep), order.TakenOn, order.ReceivedUtc, order.Status.ToString(),
            order.DueUtc, order.AcceptedUtc, notes, lines, total, order.Status == OrderLifecycleStatus.Accepted ? total : null,
            order is { HoldNote: { } note, HeldBy: { } heldBy, HeldUtc: { } heldAt } ? new OrderDecisionRecord(note, Name(heldBy), heldAt) : null,
            order is { RejectionReason: { } reason, RejectedBy: { } rejectedBy, RejectedUtc: { } rejectedAt }
                ? new OrderDecisionRecord(reason, Name(rejectedBy), rejectedAt) : null,
            fulfilment is { AnythingOutstanding: true, HasDistinctLines: true }
                ? [.. OrderDecisions.Actions(order.Status), OrderViewContract.Despatch] : OrderDecisions.Actions(order.Status),
            fulfilment?.StateName));
    }

    private static string? ReadStatus(string? status) => string.IsNullOrWhiteSpace(status)
        ? OrderViewContract.Pending
        : new[] { OrderViewContract.Pending, OrderViewContract.Accepted, OrderViewContract.Held, OrderViewContract.Rejected, OrderViewContract.All }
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
