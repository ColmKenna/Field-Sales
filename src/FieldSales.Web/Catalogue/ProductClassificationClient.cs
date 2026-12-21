namespace FieldSales.Web.Catalogue;

public sealed partial class CatalogueApiClient
{
    public async Task<CatalogueSaveResult> SetProductClassificationAsync(Guid id,
        SetProductClassificationRequest classification, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Put, $"/catalogue/products/{id}/classification",
            classification, cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }
}
