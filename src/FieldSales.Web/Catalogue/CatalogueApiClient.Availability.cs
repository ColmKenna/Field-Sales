namespace FieldSales.Web.Catalogue;

/// <summary>A product's availability (WI-076, H-14), through the Field Sales API.</summary>
public sealed partial class CatalogueApiClient
{
    public Task<CatalogueReadResult<RetirementPreview>> RetirementImpactAsync(Guid id, CancellationToken ct) =>
        ReadAsync<RetirementPreview>($"/catalogue/products/{id}/retirement-impact", ct);

    public async Task<CatalogueSaveResult> ConfirmRetirementAsync(Guid id, ConfirmRetirementRequest request, CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, $"/catalogue/products/{id}/retirement", request, ct);
        return await ReadSaveResultAsync(response, ct);
    }

    /// <summary>Sets the product's availability. Refusals come back keyed <c>State</c> or <c>ExpectedBack</c>; a change made since the
    /// panel opened comes back under the empty key.</summary>
    public async Task<CatalogueSaveResult> SetProductAvailabilityAsync(Guid id, SetProductAvailabilityRequest request,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Put, $"/catalogue/products/{id}/availability", request,
            cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }
}
