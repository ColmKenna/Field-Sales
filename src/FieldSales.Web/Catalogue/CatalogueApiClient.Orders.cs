using FieldSales.Ordering.Contracts;

namespace FieldSales.Web.Catalogue;

/// <summary>Head office's read-only order views (WI-069, T-7.1.2), through the Field Sales API's <c>/ordering/orders</c>.</summary>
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
}