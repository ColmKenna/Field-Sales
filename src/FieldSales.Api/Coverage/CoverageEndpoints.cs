using System.Security.Claims;
using FieldSales.Directory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Coverage;

public static class CoverageEndpoints
{
    public static void MapCoverageEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/coverage").RequireAuthorization("ManageCoverage");
        group.MapGet("/unassigned", (ClaimsPrincipal user, UnassignedCoverageReader store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.ReadAsync(user, ct))));
        group.MapGet("/locations/{id:guid}/page/actions", (Guid id, ClaimsPrincipal user,
            LocationCoverageReader store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.ActionsAsync(user, id, ct))));
        group.MapGet("/locations/{id:guid}/page", (Guid id, ClaimsPrincipal user,
            LocationCoverageReader store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.ReadAsync(user, id, ct))));
        group.MapGet("/locations/{id:guid}/page/history", (Guid id, ClaimsPrincipal user,
            LocationCoverageReader store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.HistoryAsync(user, id, ct))));
        group.MapGet("/transfers/sources", (string receivingRepSubject, ClaimsPrincipal user, AssignmentReviewStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.SourcesAsync(user, receivingRepSubject, ct))));
        group.MapGet("/transfers/review", (string sourceRepSubject, ClaimsPrincipal user, AssignmentTransferStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.ReviewAsync(user, sourceRepSubject, ct))));
        group.MapPost("/transfers/preview", (TransferAssignmentsRequest request, ClaimsPrincipal user, AssignmentTransferStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.PreviewAsync(user, request, ct))));
        group.MapPost("/transfers", (TransferAssignmentsRequest request, ClaimsPrincipal user, AssignmentTransferStore store, CancellationToken ct) =>
            GuardAsync(async () => { var saved = await store.SaveAsync(user, request, ct); return Results.Ok(new CoverageMutationResult(true, saved.ChangedLocations)); }));
        group.MapGet("/reps/{repSubject}/territory", (string repSubject, ClaimsPrincipal user, RepTerritoryReader store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.ReadAsync(user, repSubject, ct))));
        group.MapGet("/reps", (ClaimsPrincipal user, ReportingLineStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.RepsAsync(user, ct))));
        group.MapGet("/assignment-options", (string? repSubject, ClaimsPrincipal user, AssignmentReviewStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.OptionsAsync(user, repSubject, ct))));
        group.MapPost("/assignments/preview", (AddTerritoryAssignmentRequest request, ClaimsPrincipal user,
            TerritoryAssignmentStore store, CancellationToken ct) => GuardAsync(async () =>
                Results.Ok(await store.PreviewAddAsync(user, request, ct))));
        group.MapPost("/assignments/{id:guid}/remove/preview", (Guid id, RemoveTerritoryAssignmentRequest request, ClaimsPrincipal user,
            TerritoryAssignmentStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.PreviewRemoveAsync(user, id, request, ct))));
        group.MapPost("/assignments", (AddTerritoryAssignmentRequest request, ClaimsPrincipal user,
            TerritoryAssignmentStore store, CancellationToken ct) => GuardAsync(async () =>
            {
                var saved = await store.AddAsync(user, request, ct);
                return Results.Created($"/coverage/reps/{Uri.EscapeDataString(saved.RepSubject)}/assignments", saved);
            }));
        group.MapPost("/assignments/{id:guid}/remove", (Guid id, RemoveTerritoryAssignmentRequest request, ClaimsPrincipal user,
            TerritoryAssignmentStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.RemoveAsync(user, id, request, ct))));
        group.MapGet("/reporting-lines", (ClaimsPrincipal user, ReportingLineStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.ListAsync(user, ct)))).RequireAuthorization("HeadOfficeDirectory");
        group.MapPut("/reporting-lines/{repSubject}", (string repSubject, SetRepReportingLineRequest request,
            ClaimsPrincipal user, ReportingLineStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.SetAsync(user, repSubject, request, ct)))).RequireAuthorization("HeadOfficeDirectory");
        group.MapGet("/reps/{repSubject}/assignments", (string repSubject, ClaimsPrincipal user,
            CoverageReadStore store, CancellationToken ct) => GuardAsync(async () =>
                Results.Ok(await store.ListAssignmentsAsync(user, repSubject, ct))));
        group.MapGet("/reps/{repSubject}/locations", (string repSubject, ClaimsPrincipal user,
            CoverageReadStore store, CancellationToken ct) => GuardAsync(async () =>
                Results.Ok(await store.ListLocationsAsync(user, repSubject, ct))));
        group.MapGet("/locations/{id:guid}/owner", (Guid id, ClaimsPrincipal user,
            CoverageReadStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.FindLocationAsync(user, id, ct))));
        group.MapGet("/locations/{id:guid}/history", (Guid id, ClaimsPrincipal user,
            AssignmentHistoryReadStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.ForLocationAsync(user, id, ct))));
        group.MapGet("/reps/{repSubject}/history", (string repSubject, ClaimsPrincipal user,
            AssignmentHistoryReadStore store, CancellationToken ct) => GuardAsync(async () =>
                Results.Ok(await store.ForRepAsync(user, repSubject, ct))));
        group.MapGet("/permissions/reps", (ClaimsPrincipal user, RestrictionPermissionStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.RepsAsync(user, ct))));
        group.MapGet("/permissions/groups", (bool? includeArchived, RestrictionPermissionCohortStore store, CancellationToken ct) =>
            GuardAsync(async () => Results.Ok(await store.GroupsAsync(includeArchived ?? false, ct))));
        group.MapGet("/permissions/groups/{groupId:guid}", (Guid groupId, ClaimsPrincipal user,
            RestrictionPermissionCohortStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.ReadAsync(user, groupId, ct))));
        group.MapPost("/permissions/groups/{groupId:guid}/grants", (Guid groupId, GrantCohortPermissionRequest request,
            ClaimsPrincipal user, RestrictionPermissionCohortStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.GrantAsync(user, groupId, request, ct))));
        group.MapPost("/permissions/groups/{groupId:guid}/removals", (Guid groupId, RemoveCohortPermissionRequest request,
            ClaimsPrincipal user, RestrictionPermissionCohortStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.RemoveAsync(user, groupId, request, ct))));
        group.MapGet("/reps/{repSubject}/permissions", (string repSubject, ClaimsPrincipal user,
            RestrictionPermissionStore store, CancellationToken ct) => GuardAsync(async () =>
                OkOrNotFound(await store.ReadAsync(user, repSubject, ct))));
        group.MapPost("/reps/{repSubject}/permissions/{groupId:guid}", (string repSubject, Guid groupId,
            ChangeRestrictionPermissionRequest request, ClaimsPrincipal user, RestrictionPermissionStore store, CancellationToken ct) =>
            GuardAsync(async () => OkOrNotFound(await store.ChangeAsync(user, repSubject, groupId, request, ct))));
    }

    private static IResult OkOrNotFound<T>(T? value) where T : class => value is null ? Results.NotFound() : Results.Ok(value);

    private static async Task<IResult> GuardAsync(Func<Task<IResult>> operation)
    {
        try { return await operation(); }
        catch (CoverageReadForbiddenException) { return Results.Forbid(); }
        catch (CoverageValidationException exception) { return Results.BadRequest(new CoverageError(exception.Message, exception.Field)); }
        catch (CoveragePreviewChangedException exception) { return Results.Conflict(new CoverageError(exception.Message, Preview: exception.Preview)); }
        catch (CoverageConflictException exception) { return Results.Conflict(new CoverageError(exception.Message)); }
        catch (CoverageIdentityUnavailableException exception)
        { return Results.Json(new CoverageError(exception.Message), statusCode: StatusCodes.Status503ServiceUnavailable); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new CoverageError("This item changed. Reload it before saving.", "Version")); }
        catch (Exception exception) when (SqlServerErrors.IsUniqueViolation(exception) || SqlServerErrors.IsReferenceOrDeadlockConflict(exception))
        { return Results.Conflict(new CoverageError("This change conflicts with another saved change. Reload before saving.")); }
    }
}
