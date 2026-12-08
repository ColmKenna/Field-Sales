using System.Net;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Catalogue;

/// <summary>How a decision on an order ended: made, refused for its text (with the errors), the order unknown, refused for the
/// order's state (it moved first or doesn't allow it), or the API unavailable.</summary>
public enum OrderDecisionStatus { Made, Invalid, Missing, NotAllowed, Unavailable }

public sealed record OrderDecisionResult(OrderDecisionStatus Status, IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>Head office's order views (WI-069, T-7.1.2) and hand decisions (WI-070, T-7.2.1), through the Field Sales API's
/// <c>/ordering/orders</c>.</summary>
public sealed partial class CatalogueApiClient
{
    public Task<CatalogueReadResult<OrderListPage>> ReadOrdersAsync(DateOnly? date, string? status, Guid? location, string? rep,
        string? search, int page, CancellationToken cancellationToken)
    {
        List<string> query = [$"page={page}"];
        if (date is DateOnly day) query.Add($"date={day:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(status)) query.Add($"status={Uri.EscapeDataString(status)}");
        if (location is Guid id) query.Add($"location={id}");
        if (!string.IsNullOrWhiteSpace(rep)) query.Add($"rep={Uri.EscapeDataString(rep)}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"q={Uri.EscapeDataString(search.Trim())}");
        return ReadAsync<OrderListPage>($"{OrderViewContract.OrdersPath}?{string.Join("&", query)}", cancellationToken);
    }

    public Task<CatalogueReadResult<OrderRecord>> ReadOrderAsync(Guid id, CancellationToken cancellationToken) =>
        ReadAsync<OrderRecord>(OrderViewContract.OrderPath(id), cancellationToken);

    /// <summary>One page of every Held order, oldest hold first (H-06, T-7.2.2).</summary>
    public Task<CatalogueReadResult<HeldOrderList>> ReadHeldOrdersAsync(int page, CancellationToken cancellationToken) =>
        ReadAsync<HeldOrderList>(OrderViewContract.HeldPagePath(page), cancellationToken);

    public Task<OrderDecisionResult> HoldOrderAsync(Guid id, string? note, CancellationToken cancellationToken) =>
        DecideAsync(OrderViewContract.HoldPath(id), new OrderHoldRequest(note), cancellationToken);

    public Task<OrderDecisionResult> RejectOrderAsync(Guid id, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(OrderViewContract.RejectPath(id), new OrderRejectRequest(reason), cancellationToken);

    public Task<OrderDecisionResult> ReleaseOrderAsync(Guid id, CancellationToken cancellationToken) =>
        DecideAsync(OrderViewContract.ReleasePath(id), null, cancellationToken);

    /// <summary>What H-03 needs to record a despatch against the order (T-7.3.1).</summary>
    public Task<CatalogueReadResult<DespatchForm>> ReadDespatchFormAsync(Guid id, CancellationToken cancellationToken) =>
        ReadAsync<DespatchForm>(OrderViewContract.DespatchFormPath(id), cancellationToken);

    /// <summary>Records what the warehouse sent. Refused entries come back keyed by "despatchedOn", "lines" or a line's id; a
    /// conflict means the order isn't Accepted or another despatch was recorded first.</summary>
    public Task<OrderDecisionResult> RecordDespatchAsync(Guid id, DespatchRequest despatch, CancellationToken cancellationToken) =>
        DecideAsync(OrderViewContract.DespatchesPath(id), despatch, cancellationToken);

    private async Task<OrderDecisionResult> DecideAsync(string path, object? body, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, path, body, cancellationToken);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent => new(OrderDecisionStatus.Made),
            HttpStatusCode.BadRequest when await ReadErrorsAsync(response, cancellationToken) is { } errors => new(OrderDecisionStatus.Invalid, errors),
            HttpStatusCode.NotFound => new(OrderDecisionStatus.Missing),
            HttpStatusCode.Conflict => new(OrderDecisionStatus.NotAllowed),
            _ => new(OrderDecisionStatus.Unavailable)
        };
    }
}