namespace FieldSales.Web.Catalogue;

public enum AddProductAttributeStatus { Saved, Invalid, Missing, Unavailable }
public sealed record AddProductAttributeResult(AddProductAttributeStatus Status,
    IReadOnlyDictionary<string, string[]>? Errors = null);

public sealed partial class CatalogueApiClient
{
    public async Task<AddProductAttributeResult> AddProductAttributeAsync(Guid id,
        AddProductAttributeRequest attribute, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, $"/catalogue/products/{id}/attributes",
            attribute, cancellationToken);
        return await MapSaveResultAsync<AddProductAttributeResult>(response, cancellationToken, new(AddProductAttributeStatus.Saved),
            new(AddProductAttributeStatus.Unavailable), errors => new(AddProductAttributeStatus.Invalid, errors),
            new(AddProductAttributeStatus.Missing));
    }
}
