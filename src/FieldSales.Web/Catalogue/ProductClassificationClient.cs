namespace FieldSales.Web.Catalogue;

public enum SetProductClassificationStatus { Saved, Invalid, Missing, Unavailable }
public sealed record SetProductClassificationResult(SetProductClassificationStatus Status,
    IReadOnlyDictionary<string, string[]>? Errors = null);

public sealed partial class CatalogueApiClient
{
    public async Task<SetProductClassificationResult> SetProductClassificationAsync(Guid id,
        SetProductClassificationRequest classification, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Put, $"/catalogue/products/{id}/classification",
            classification, cancellationToken);
        return await MapSaveResultAsync<SetProductClassificationResult>(response, cancellationToken, new(SetProductClassificationStatus.Saved),
            new(SetProductClassificationStatus.Unavailable), errors => new(SetProductClassificationStatus.Invalid, errors),
            new(SetProductClassificationStatus.Missing));
    }
}
