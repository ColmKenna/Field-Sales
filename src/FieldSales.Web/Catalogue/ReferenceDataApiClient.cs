using FieldSales.ReferenceData;

namespace FieldSales.Web.Catalogue;

public sealed partial class CatalogueApiClient
{
    public Task<CatalogueReadResult<ReferenceListViewModel>> ReferenceListAsync(string key, bool showArchived, CancellationToken cancellationToken) =>
        ReadAsync<ReferenceListViewModel>($"/catalogue/reference-data/{Uri.EscapeDataString(key)}?showArchived={showArchived}", cancellationToken);

    public Task<CatalogueReadResult<ReferenceListItem>> ReferenceItemAsync(string key, Guid id, CancellationToken cancellationToken) =>
        ReadAsync<ReferenceListItem>($"/catalogue/reference-data/{Uri.EscapeDataString(key)}/{id}", cancellationToken);

    public async Task<CatalogueSaveResult> SaveReferenceNameAsync(string key, Guid? id, string name,
        CancellationToken cancellationToken)
    {
        string path = $"/catalogue/reference-data/{Uri.EscapeDataString(key)}";
        using var response = await SendAsync(id is null ? HttpMethod.Post : HttpMethod.Put,
            id is null ? path : $"{path}/{id}/name", new { Name = name }, cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }

    public async Task<CatalogueSaveResult> RetireReferenceAsync(string key, Guid id, ReferenceAction action,
        CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post,
            $"/catalogue/reference-data/{Uri.EscapeDataString(key)}/{id}/retire", new { Action = action }, cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }
}
