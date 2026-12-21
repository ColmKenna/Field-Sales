namespace FieldSales.Web.Catalogue;

public sealed partial class CatalogueApiClient
{
    public async Task<CatalogueSaveResult> AddProductAttributeAsync(Guid id,
        AddProductAttributeRequest attribute, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, $"/catalogue/products/{id}/attributes",
            attribute, cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }
}
