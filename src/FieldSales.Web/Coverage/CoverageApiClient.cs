using System.Net;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Directory;
using FieldSales.Web.Security;

namespace FieldSales.Web.Coverage;

public sealed partial class CoverageApiClient(HttpClient client, IHttpContextAccessor contexts)
{
    public Task<DirectoryResult<UnassignedCoveragePage>> UnassignedAsync(CancellationToken ct) =>
        SendAsync<UnassignedCoveragePage>(HttpMethod.Get, "/coverage/unassigned", null, ct);
    public async Task<DirectoryResult<LocationCoverageActions>> LocationActionsAsync(Guid id, CancellationToken ct)
    {
        var result = await SendAsync<LocationCoverageActions>(HttpMethod.Get, $"/coverage/locations/{id}/page/actions", null, ct);
        return result.Success && result.Value!.Location.LocationId != id ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<LocationCoveragePage>> LocationAsync(Guid id, CancellationToken ct)
    {
        var result = await SendAsync<LocationCoveragePage>(HttpMethod.Get, $"/coverage/locations/{id}/page", null, ct);
        return result.Success && result.Value!.LocationId != id ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<LocationCoverageHistoryPage>> LocationHistoryAsync(Guid id, CancellationToken ct)
    {
        var result = await SendAsync<LocationCoverageHistoryPage>(HttpMethod.Get, $"/coverage/locations/{id}/page/history", null, ct);
        return result.Success && result.Value!.LocationId != id ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public Task<DirectoryResult<StaffChoice[]>> RepsAsync(CancellationToken ct) =>
        SendAsync<StaffChoice[]>(HttpMethod.Get, "/coverage/reps", null, ct);
    public async Task<DirectoryResult<RepTerritoryPage>> TerritoryAsync(string rep, CancellationToken ct)
    {
        var result = await SendAsync<RepTerritoryPage>(HttpMethod.Get, "/coverage/reps/" + Uri.EscapeDataString(rep) + "/territory", null, ct);
        return result.Success && result.Value!.Rep.Subject != rep ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<TransferReview>> TransferReviewAsync(string source, CancellationToken ct)
    {
        var result = await SendAsync<TransferReview>(HttpMethod.Get, "/coverage/transfers/review?sourceRepSubject=" + Uri.EscapeDataString(source), null, ct);
        return result.Success && result.Value!.SourceRep.Subject != source ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<TransferSourceOptions>> TransferSourcesAsync(string recipient, CancellationToken ct)
    {
        var result = await SendAsync<TransferSourceOptions>(HttpMethod.Get, "/coverage/transfers/sources?receivingRepSubject=" + Uri.EscapeDataString(recipient), null, ct);
        return result.Success && result.Value!.ReceivingRep.Subject != recipient ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<AssignmentImpactDetails>> PreviewTransferAsync(TransferAssignmentsRequest value, CancellationToken ct)
    {
        var result = await SendAsync<AssignmentImpactDetails>(HttpMethod.Post, "/coverage/transfers/preview", value, ct);
        return result.Success && result.Value!.Action != "Transfer" ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public Task<DirectoryResult<AssignmentSaveResult>> SaveTransferAsync(TransferAssignmentsRequest value, CancellationToken ct) =>
        SaveAsync("/coverage/transfers", value, ct, true);

    public Task<DirectoryResult<PermissionRepChoice[]>> PermissionRepsAsync(CancellationToken ct) =>
        SendAsync<PermissionRepChoice[]>(HttpMethod.Get, "/coverage/permissions/reps", null, ct);
    public async Task<DirectoryResult<PermissionGroupChoice[]>> PermissionGroupsAsync(CancellationToken ct, bool includeArchived = false)
    {
        var result = await SendAsync<PermissionGroupChoice[]>(HttpMethod.Get,
            "/coverage/permissions/groups" + (includeArchived ? "?includeArchived=true" : ""), null, ct);
        return result.Success && !includeArchived && result.Value!.Any(group => group.Archived)
            ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<GroupPermissionsPage>> GroupPermissionsAsync(Guid group, CancellationToken ct)
    {
        var result = await SendAsync<GroupPermissionsPage>(HttpMethod.Get, "/coverage/permissions/groups/" + group, null, ct);
        return result.Success && result.Value!.Group.RestrictionGroupId != group ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<CohortPermissionGrantResult>> GrantCohortPermissionAsync(Guid group,
        GrantCohortPermissionRequest value, CancellationToken ct)
    {
        var result = await SendAsync<CohortPermissionGrantResult>(HttpMethod.Post,
            "/coverage/permissions/groups/" + group + "/grants", value, ct);
        return result.Success && !EchoesCohortRequest(group, value.Reps, value.Reason, result.Value!.RestrictionGroupId, result.Value.Changes)
            ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    public async Task<DirectoryResult<CohortPermissionRemovalResult>> RemoveCohortPermissionAsync(Guid group,
        RemoveCohortPermissionRequest value, CancellationToken ct)
    {
        var result = await SendAsync<CohortPermissionRemovalResult>(HttpMethod.Post,
            "/coverage/permissions/groups/" + group + "/removals", value, ct);
        return result.Success && !EchoesCohortRequest(group, value.Reps, value.Reason, result.Value!.RestrictionGroupId, result.Value.Changes)
            ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    /// <summary>Whether a cohort grant or removal reports exactly the group, reps and reason that were sent.</summary>
    private static bool EchoesCohortRequest(Guid group, IReadOnlyList<CohortPermissionSelection> reps, string? reason,
        Guid reportedGroup, IReadOnlyList<RestrictionPermissionChangeDetails> changes)
    {
        string? sentReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var sent = reps.Select(row => row.RepSubject).ToHashSet(StringComparer.Ordinal);
        return reportedGroup == group && changes.Count == reps.Count
            && sent.SetEquals(changes.Select(row => row.Rep.Subject))
            && changes.All(row => row.Reason == sentReason);
    }
    public async Task<DirectoryResult<RepPermissionsPage>> RepPermissionsAsync(string rep, CancellationToken ct)
    {
        var result = await SendAsync<RepPermissionsPage>(HttpMethod.Get, "/coverage/reps/" + Uri.EscapeDataString(rep) + "/permissions", null, ct);
        return result.Success && result.Value!.Rep.Subject != rep ? new(HttpStatusCode.ServiceUnavailable) : result;
    }
    // A POST is never retried automatically (AddSafeReadResilience); the page reloads before another attempt.
    public async Task<DirectoryResult<RestrictionPermissionChangeDetails>> ChangePermissionAsync(string rep, Guid group,
        ChangeRestrictionPermissionRequest value, CancellationToken ct)
    {
        var result = await SendAsync<RestrictionPermissionChangeDetails>(HttpMethod.Post,
            "/coverage/reps/" + Uri.EscapeDataString(rep) + "/permissions/" + group, value, ct);
        return result.Success && (result.Value!.Rep.Subject != rep || result.Value.RestrictionGroupId != group
            || result.Value.Change != value.Change) ? new(HttpStatusCode.ServiceUnavailable) : result;
    }

    public Task<DirectoryResult<ReportingLinesPage>> ReportingLinesAsync(CancellationToken ct) =>
        SendAsync<ReportingLinesPage>(HttpMethod.Get, "/coverage/reporting-lines", null, ct);
    public Task<DirectoryResult<RepReportingLineDetails>> SetReportingLineAsync(string rep, SetRepReportingLineRequest value, CancellationToken ct) =>
        SendAsync<RepReportingLineDetails>(HttpMethod.Put, "/coverage/reporting-lines/" + Uri.EscapeDataString(rep), value, ct);

    public Task<DirectoryResult<AssignmentReviewOptions>> OptionsAsync(string? rep, CancellationToken ct) =>
        SendAsync<AssignmentReviewOptions>(HttpMethod.Get, "/coverage/assignment-options?repSubject=" + Uri.EscapeDataString(rep ?? ""), null, ct);
    public Task<DirectoryResult<AssignmentImpactDetails>> PreviewAddAsync(AddTerritoryAssignmentRequest value, CancellationToken ct) =>
        SendAsync<AssignmentImpactDetails>(HttpMethod.Post, "/coverage/assignments/preview", value, ct);
    public Task<DirectoryResult<AssignmentImpactDetails>> PreviewRemoveAsync(Guid id, RemoveTerritoryAssignmentRequest value, CancellationToken ct) =>
        SendAsync<AssignmentImpactDetails>(HttpMethod.Post, $"/coverage/assignments/{id}/remove/preview", value, ct);
    public Task<DirectoryResult<AssignmentSaveResult>> SaveAddAsync(AddTerritoryAssignmentRequest value, CancellationToken ct) =>
        SaveAsync("/coverage/assignments", value, ct);
    public Task<DirectoryResult<AssignmentSaveResult>> SaveRemoveAsync(Guid id, RemoveTerritoryAssignmentRequest value, CancellationToken ct) =>
        SaveAsync($"/coverage/assignments/{id}/remove", value, ct);

    // Writes are never retried automatically. A 409 may carry the new preview,
    // which the page renders with another explicit confirmation action.
    private async Task<DirectoryResult<AssignmentSaveResult>> SaveAsync(string path, object value, CancellationToken ct, bool transfer = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(value) };
        if (!await StaffApiTransport.AuthorizeAsync(request, contexts.HttpContext)) return new(HttpStatusCode.Unauthorized);
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return await ReadSaveSuccessAsync(response, transfer, ct);
            if (StaffApiTransport.IsRefusal(response.StatusCode))
                return await ReadSaveRefusalAsync(response, transfer, ct);
            return new(response.StatusCode);
        }
        catch (Exception exception) when (StaffApiTransport.IsOutage(exception, ct) || StaffApiTransport.IsUnreadable(exception))
        { return new(HttpStatusCode.ServiceUnavailable); }
    }

    private static async Task<DirectoryResult<AssignmentSaveResult>> ReadSaveSuccessAsync(HttpResponseMessage response,
        bool transfer, CancellationToken ct)
    {
        if (transfer)
        {
            var saved = await response.Content.ReadFromJsonAsync<CoverageMutationResult>(ct);
            if (saved is null || !saved.Saved || saved.ChangedLocations < 0) return new(HttpStatusCode.ServiceUnavailable);
        }

        return new(response.StatusCode, new(true));
    }

    private static async Task<DirectoryResult<AssignmentSaveResult>> ReadSaveRefusalAsync(HttpResponseMessage response,
        bool transfer, CancellationToken ct)
    {
        var error = await response.Content.ReadFromJsonAsync<CoverageError>(ct);
        if (error?.Preview is { } preview && (!ValidPreview(preview) || transfer && preview.Action != "Transfer"))
            return new(HttpStatusCode.ServiceUnavailable);
        return new(response.StatusCode, new(false, error?.Preview), error?.Error, error?.Field);
    }

    private async Task<DirectoryResult<T>> SendAsync<T>(HttpMethod method, string path, object? value, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = value is null ? null : JsonContent.Create(value) };
        if (!await StaffApiTransport.AuthorizeAsync(request, contexts.HttpContext)) return new(HttpStatusCode.Unauthorized);
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                if (StaffApiTransport.IsRefusal(response.StatusCode))
                {
                    var error = await response.Content.ReadFromJsonAsync<CoverageError>(ct);
                    return new(response.StatusCode, Error: error?.Error ?? "This change could not be saved.", Field: error?.Field);
                }
                return new(response.StatusCode);
            }
            var result = await response.Content.ReadFromJsonAsync<T>(ct);
            return IsUsable(result) ? new(response.StatusCode, result) : new(HttpStatusCode.ServiceUnavailable);
        }
        catch (Exception exception) when (StaffApiTransport.IsOutage(exception, ct) || StaffApiTransport.IsUnreadable(exception))
        { return new(HttpStatusCode.ServiceUnavailable); }
    }
}

public sealed record AssignmentSaveResult(bool Saved, AssignmentImpactDetails? Preview = null);
