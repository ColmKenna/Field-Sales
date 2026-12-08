using System.Security.Claims;
using FieldSales.Api.Directory;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Ordering;

/// <summary>Despatch recording (T-7.3.1, H-03): what the warehouse sent against an Accepted order's lines, as many times as
/// needed.</summary>
public static partial class OrderViewEndpoints
{
    /// <summary>What H-03 shows: each line as ordered, what has been sent against it and what is outstanding, and today's date.
    /// An order that isn't Accepted comes back too, so the page can say why nothing can be recorded.</summary>
    private static async Task<IResult> ReadDespatchFormAsync(Guid id, OrderDespatches despatches, DirectoryDbContext directory,
        OrderingDbContext db, CancellationToken cancellationToken)
    {
        if (await despatches.ReadAsync(id, cancellationToken) is not { } state) return Results.NotFound();
        Guid locationId = await db.Orders.Where(order => order.Id == id).Select(order => order.LocationId).SingleAsync(cancellationToken);
        IReadOnlyDictionary<Guid, string> locations = await LocationNamesAsync(directory, [locationId], cancellationToken);
        bool accepted = state.Status == OrderLifecycleStatus.Accepted;
        return Results.Ok(new DespatchForm(id, OrderViewContract.Reference(id), LocationName(locations, locationId), state.Status.ToString(),
            accepted ? state.Fulfilment.StateName : null, state.Today, state.AcceptedOn,
            [.. state.Fulfilment.Lines.Select(line => new DespatchFormLine(line.Line.Id, line.Line.ProductCode, line.Line.ProductName,
                line.Line.Quantity, line.Line.Unit, Sent(line), line.Outstanding))]));
    }

    private static async Task<IResult> RecordDespatchAsync(Guid id, DespatchRequest? request, ClaimsPrincipal user,
        OrderDespatches despatches, CancellationToken cancellationToken)
    {
        if (request?.DespatchedOn is not { } despatchedOn) return Invalid(OrderFulfilment.DateField, "Enter the despatch date.");
        DespatchEntry entry = new(despatchedOn, [.. (request.Lines ?? []).Select(line => (line.LineId, line.Quantity))]);
        OrderDespatchResult result = await despatches.RecordAsync(id, entry, OrderDespatchSource.HeadOffice, user.GetStaffSubject()!,
            cancellationToken);
        return result.Outcome switch
        {
            OrderDespatchOutcome.Made => Results.NoContent(),
            OrderDespatchOutcome.Missing => Results.NotFound(),
            OrderDespatchOutcome.Invalid => Results.ValidationProblem(result.Problems.ToDictionary(problem => problem.Key,
                problem => new[] { problem.Value })),
            OrderDespatchOutcome.NotAllowed => Results.Problem("Only an Accepted order can have a despatch recorded.",
                statusCode: StatusCodes.Status409Conflict),
            _ => Results.Problem("Another despatch was recorded for this order first. Reload it to see what is outstanding now.",
                statusCode: StatusCodes.Status409Conflict)
        };
    }

    private static OrderLineSent[] Sent(LineFulfilment line) => [.. line.Sent.Select(sent => new OrderLineSent(sent.On, sent.Quantity))];
}
