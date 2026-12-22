using FieldSales.Directory.Contracts;

namespace FieldSales.Web.Directory;

public sealed partial class DirectoryApiClient
{
    public Task<DirectoryResult<CustomerSummary[]>> CustomersAsync(CancellationToken ct) =>
        GetAsync<CustomerSummary[]>("/directory/customers", ct);

    public Task<DirectoryResult<CustomerSearchResponse>> SearchCustomersAsync(string? query,
        int? page = null, int? pageSize = null, CancellationToken ct = default)
    {
        List<string> filters = [];
        if (!string.IsNullOrEmpty(query)) filters.Add("q=" + Uri.EscapeDataString(query));
        if (page is int pageNumber) filters.Add("page=" + pageNumber);
        if (pageSize is int limit) filters.Add("pageSize=" + limit);
        string path = filters.Count == 0
            ? "/directory/customers/search"
            : "/directory/customers/search?" + string.Join('&', filters);
        return GetAsync<CustomerSearchResponse>(path, ct);
    }

    public Task<DirectoryResult<CustomerDetails>> CustomerAsync(Guid id, CancellationToken ct) =>
        ExpectingAsync(GetAsync<CustomerDetails>($"/directory/customers/{id}", ct), id, customer => customer.Id);

    public Task<DirectoryResult<CustomerDetails>> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken ct) =>
        SendJsonAsync<CustomerDetails>(HttpMethod.Post, "/directory/customers", request, ct);

    public Task<DirectoryResult<LocationDetails>> LocationAsync(Guid id, CancellationToken ct) =>
        ExpectingAsync(GetAsync<LocationDetails>($"/directory/locations/{id}", ct), id, location => location.Id);

    public Task<DirectoryResult<LocationDetails>> AddLocationAsync(Guid customerId, CreateLocationRequest request, CancellationToken ct) =>
        SendJsonAsync<LocationDetails>(HttpMethod.Post, $"/directory/customers/{customerId}/locations", request, ct);

    public Task<DirectoryResult<LocationDetails>> EditLocationAsync(Guid id, EditLocationRequest request, CancellationToken ct) =>
        SendJsonAsync<LocationDetails>(HttpMethod.Put, $"/directory/locations/{id}", request, ct);
}
