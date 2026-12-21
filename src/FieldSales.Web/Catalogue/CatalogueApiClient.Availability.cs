namespace FieldSales.Web.Catalogue;

public enum SaveAvailabilityStatus { Saved, Invalid, Missing, Unavailable }
public sealed record SaveAvailabilityResult(SaveAvailabilityStatus Status, IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>A product's availability (WI-076, H-14), through the Field Sales API.</summary>
public sealed partial class CatalogueApiClient
{
    public Task<CatalogueReadResult<RetirementPreview>> RetirementImpactAsync(Guid id, CancellationToken ct) =>
        ReadAsync<RetirementPreview>($"/catalogue/products/{id}/retirement-impact", ct);

    public async Task<SaveAvailabilityResult> ConfirmRetirementAsync(Guid id, ConfirmRetirementRequest request, CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, $"/catalogue/products/{id}/retirement", request, ct);
        return await MapSaveResultAsync<SaveAvailabilityResult>(response, ct, new(SaveAvailabilityStatus.Saved),
            new(SaveAvailabilityStatus.Unavailable), errors => new(SaveAvailabilityStatus.Invalid, errors), new(SaveAvailabilityStatus.Missing));
    }

    /// <summary>Sets the product's availability. Refusals come back keyed <c>State</c> or <c>ExpectedBack</c>; a change made since the
    /// panel opened comes back under the empty key.</summary>
    public async Task<SaveAvailabilityResult> SetProductAvailabilityAsync(Guid id, SetProductAvailabilityRequest request,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Put, $"/catalogue/products/{id}/availability", request,
            cancellationToken);
        return await MapSaveResultAsync<SaveAvailabilityResult>(response, cancellationToken, new(SaveAvailabilityStatus.Saved),
            new(SaveAvailabilityStatus.Unavailable), errors => new(SaveAvailabilityStatus.Invalid, errors), new(SaveAvailabilityStatus.Missing));
    }
}
