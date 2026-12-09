using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FieldSales.Web.Catalogue;

public sealed partial class CatalogueApiClient
{
    private async Task<CatalogueReadResult<T>> ReadAsync<T>(string path, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new(response.StatusCode switch
            {
                HttpStatusCode.NotFound => CatalogueReadStatus.Missing,
                HttpStatusCode.Unauthorized => CatalogueReadStatus.Unauthorized,
                HttpStatusCode.Forbidden => CatalogueReadStatus.Forbidden,
                _ => CatalogueReadStatus.Unavailable
            });
        T? body = await ReadBodyAsync<T>(response, cancellationToken);
        return !HasRequiredContent(body) ? new(CatalogueReadStatus.Unavailable) : new(CatalogueReadStatus.Found, body);
    }

    private static bool HasRequiredContent<T>(T? body) => body switch
    {
        null => false,
        FieldSales.StaffAccess.StaffSessionResponse session => !string.IsNullOrWhiteSpace(session.Subject) && session.Roles is not null,
        ProductSearchResponse search => search.Items is not null && search.Categories is not null && search.Brands is not null
            && search.Items.All(item => item is not null && item.Code is not null && item.Name is not null
                && item.Breadcrumb is not null && item.Breadcrumb.All(part => part is not null && part.Name is not null)
                && item.State is not null && item.Unit is not null && (item.PrimaryBrand is null || item.PrimaryBrand.Name is not null))
            && search.Categories.All(category => category is not null && category.Path is not null)
            && search.Brands.All(brand => brand is not null && brand.Name is not null),
        ProductDetails details => details.Product is not null && details.Product.Name is not null
            && details.Breadcrumb is not null && details.PriceHistory is not null && details.Attributes is not null
            && (details.QuantityBreaks is null || details.QuantityBreaks.All(entry => entry is not null))
            && (details.Availability is null || details.Availability.Label is not null),
        CategoryDetails details => details.Category is not null && details.Category.Name is not null
            && details.Breadcrumb is not null && details.Children is not null && details.Products is not null,
        FieldSales.ReferenceData.ReferenceListViewModel list => list.Items is not null && list.SelectedList is not null && list.AvailableLists is not null,
        FieldSales.ReferenceData.ReferenceListItem item => item.Name is not null && item.Usage is not null,
        PriceTierDetails tier => tier.Name is not null && tier.Overrides is not null && PriceTierShapes.IsKnown(tier.Shape)
            && tier.Overrides.All(entry => entry is not null && entry.Code is not null && entry.Name is not null && entry.Unit is not null),
        IReadOnlyList<PriceTierListItem> tiers => tiers.All(tier => tier is not null && tier.Name is not null && PriceTierShapes.IsKnown(tier.Shape)),
        CustomerTiersDetails held => held.HeldTierIds is not null && held.Tiers is not null
            && held.Tiers.All(tier => tier is not null && tier.Name is not null && PriceTierShapes.IsKnown(tier.Shape)),
        CustomerPriceSample sample => sample.MostOrdered is not null && sample.Found is not null
            && sample.MostOrdered.Concat(sample.Found).All(row => row is not null && row.Code is not null && row.Name is not null && row.Unit is not null),
        FieldSales.Ordering.Contracts.OrderListPage list => list.Status is not null && list.Orders is not null
            && list.Locations is not null && list.Reps is not null
            && list.Orders.All(order => order is not null && order.Reference is not null && order.Location is not null
                && order.Rep is not null && order.Status is not null)
            && list.Locations.Concat(list.Reps).All(choice => choice is not null && choice.Value is not null && choice.Name is not null),
        FieldSales.Ordering.Contracts.HeldOrderList held => held.Orders is not null
            && held.Orders.All(order => order is not null && order.Reference is not null && order.Location is not null && order.Note is not null),
        FieldSales.Ordering.Contracts.OrderRecord order => order.Reference is not null && order.Location is not null
            && order.CapturedBy is not null && order.Status is not null && order.Notes is not null && order.Lines is not null
            && order.Notes.All(note => note is not null)
            && order.Lines.All(line => line is not null && line.ProductName is not null && line.Unit is not null && line.PriceLabel is not null
                && (line.Sent is null || line.Sent.All(sent => sent is not null))),
        FieldSales.Ordering.Contracts.DespatchForm form => form.Reference is not null && form.Location is not null && form.Status is not null
            && form.Lines is not null && form.Lines.All(line => line is not null && line.ProductName is not null && line.ProductCode is not null
                && line.Unit is not null && line.Sent is not null && line.Sent.All(sent => sent is not null)),
        IReadOnlyList<CategoryItem> categories => categories.All(category => category is not null && category.Name is not null),
        IReadOnlyList<CategorySearchResult> found => found.All(result => result is not null && result.Path is not null),
        IReadOnlyList<ProductCategoryChoice> choices => choices.All(choice => choice is not null && choice.Path is not null),
        IReadOnlyList<ProductOrderUnit> units => units.All(unit => unit is not null && unit.Unit is not null && unit.Orders >= 0),
        IReadOnlyList<FieldSales.Ordering.Contracts.OrderReleaseListItem> releases =>
            releases.All(release => release is not null && release.Status is not null),
        // As in the Directory and Coverage clients, a reply type with no checks is refused rather than shown unchecked.
        _ => false
    };

    private static async Task<T?> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try { return await response.Content.ReadFromJsonAsync<T>(cancellationToken); }
        catch (JsonException) { return default; }
        catch (NotSupportedException) { return default; }
        catch (HttpRequestException) { return default; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return default; }
    }

    private static async Task<IReadOnlyDictionary<string, string[]>?> ReadErrorsAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.BadRequest)
            return (await ReadBodyAsync<ProductValidationErrors>(response, cancellationToken))?.Errors;
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            ProductSaveError? error = await ReadBodyAsync<ProductSaveError>(response, cancellationToken);
            if (error?.Field is not null && error.Error is not null)
                return new Dictionary<string, string[]> { [error.Field] = [error.Error] };
        }
        return null;
    }
}
