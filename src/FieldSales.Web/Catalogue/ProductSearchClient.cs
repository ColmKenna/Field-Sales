namespace FieldSales.Web.Catalogue;

public sealed partial class CatalogueApiClient
{
    public Task<CatalogueReadResult<ProductSearchResponse>> SearchProductsAsync(string query,
        Guid? categoryId, Guid? brandId, CancellationToken cancellationToken) =>
        SearchProductsAsync(query, categoryId, brandId, null, null, null, cancellationToken);

    public Task<CatalogueReadResult<ProductSearchResponse>> SearchProductsAsync(string query,
        Guid? categoryId, Guid? brandId, int? page = null, int? pageSize = null, bool? includeChoices = null,
        CancellationToken cancellationToken = default)
    {
        List<string> filters = ["q=" + Uri.EscapeDataString(query)];
        if (categoryId is Guid category) filters.Add("categoryId=" + category);
        if (brandId is Guid brand) filters.Add("brandId=" + brand);
        if (page is int pageNumber) filters.Add("page=" + pageNumber);
        if (pageSize is int limit) filters.Add("pageSize=" + limit);
        if (includeChoices is bool choices) filters.Add("includeChoices=" + (choices ? "true" : "false"));
        return ReadAsync<ProductSearchResponse>("/catalogue/products/search?" + string.Join('&', filters), cancellationToken);
    }
}
