namespace FieldSales.Web.Catalogue;

/// <summary>A product's quantity breaks (WI-062, H-22), through the Field Sales API.</summary>
public sealed partial class CatalogueApiClient
{
    /// <summary>Replaces the product's breaks with <paramref name="breaks"/>; refusals come back keyed <c>Breaks[i].FromQuantity</c>
    /// and <c>Breaks[i].Price</c>, by position in <paramref name="breaks"/>.</summary>
    public async Task<CatalogueSaveResult> SetProductQuantityBreaksAsync(Guid id, IReadOnlyList<QuantityBreakRequestItem> breaks,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Put, $"/catalogue/products/{id}/quantity-breaks",
            new SetProductQuantityBreaksRequest(breaks), cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }
}
