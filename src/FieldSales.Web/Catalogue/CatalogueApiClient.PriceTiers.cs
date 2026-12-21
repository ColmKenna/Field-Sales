using System.Net;

namespace FieldSales.Web.Catalogue;

/// <summary>Head office's price tiers (WI-060, WI-061, H-20), through the Field Sales API's <c>/pricing/tiers</c>.</summary>
public sealed partial class CatalogueApiClient
{
    private const string TiersPath = "/pricing/tiers";

    public Task<CatalogueReadResult<IReadOnlyList<PriceTierListItem>>> ReadPriceTiersAsync(CancellationToken cancellationToken) =>
        ReadAsync<IReadOnlyList<PriceTierListItem>>(TiersPath, cancellationToken);

    public Task<CatalogueReadResult<PriceTierDetails>> ReadPriceTierAsync(Guid id, CancellationToken cancellationToken) =>
        ReadAsync<PriceTierDetails>($"{TiersPath}/{id}", cancellationToken);

    /// <summary>Creates a tier of <paramref name="shape"/> (<see cref="PriceTierShapes"/>); a price list takes no percentage.</summary>
    public async Task<CatalogueSaveResult> CreatePriceTierAsync(string? name, decimal? percentOff, string shape,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, TiersPath, new SavePriceTierRequest(name, percentOff, shape),
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Created)
            return await ReadBodyAsync<PriceTierListItem>(response, cancellationToken) is { } created
                ? new(CatalogueSaveStatus.Saved, Id: created.Id)
                : new(CatalogueSaveStatus.Unavailable);
        return await ReadSaveResultAsync(response, cancellationToken);
    }

    public async Task<CatalogueSaveResult> ChangePriceTierAsync(Guid id, string? name, decimal? percentOff,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Put, $"{TiersPath}/{id}",
            new SavePriceTierRequest(name, percentOff), cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }

    /// <summary>Changes the tier to <paramref name="shape"/> (WI-061 D1, D4): a price list takes no percentage, a percentage tier its
    /// new default.</summary>
    public async Task<CatalogueSaveResult> ChangePriceTierShapeAsync(Guid id, string shape, decimal? percentOff,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Put, $"{TiersPath}/{id}/shape",
            new ChangePriceTierShapeRequest(shape, percentOff), cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }

    public async Task<CatalogueSaveResult> SetPriceTierOverrideAsync(Guid id, Guid productId, decimal? percentOff, decimal? fixedPrice,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Put, $"{TiersPath}/{id}/overrides/{productId}",
            new SetPriceTierOverrideRequest(percentOff, fixedPrice), cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }

    public async Task<CatalogueSaveResult> RemovePriceTierOverrideAsync(Guid id, Guid productId, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Delete, $"{TiersPath}/{id}/overrides/{productId}", null,
            cancellationToken);
        return await ReadSaveResultAsync(response, cancellationToken);
    }
}
