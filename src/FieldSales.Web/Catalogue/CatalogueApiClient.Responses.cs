using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldSales.Web.ReferenceData;
using FieldSales.Web.Security;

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
        FieldSales.StaffAccess.StaffSessionResponse session => ValidSession(session),
        ProductSearchResponse search => ValidProductSearch(search),
        ProductDetails details => ValidProductDetails(details),
        RetirementPreview preview => preview is { StockedLocations: >= 0, RecentOrders: >= 0, OpenOrders: >= 0, WindowDays: > 0 }
            && !string.IsNullOrWhiteSpace(preview.PreviewProof),
        CategoryDetails details => ValidCategoryDetails(details),
        FieldSales.ReferenceData.ReferenceListViewModel list => ReferenceDataReplyValidator.ValidReferenceList(list, requireVersion: false),
        FieldSales.ReferenceData.ReferenceListItem item => ReferenceDataReplyValidator.ValidReferenceItem(item, requireVersion: false),
        PriceTierDetails tier => ValidPriceTier(tier),
        IReadOnlyList<PriceTierListItem> tiers => ValidPriceTiers(tiers),
        CustomerTiersDetails held => ValidCustomerTiers(held),
        CustomerPriceSample sample => ValidCustomerPriceSample(sample),
        FieldSales.Ordering.Contracts.OrderListPage list => ValidOrderList(list),
        FieldSales.Ordering.Contracts.HeldOrderList held => ValidHeldOrders(held),
        FieldSales.Ordering.Contracts.OrderRecord order => ValidOrderRecord(order),
        FieldSales.Ordering.Contracts.DespatchForm form => ValidDespatchForm(form),
        IReadOnlyList<CategoryItem> categories => ValidCategories(categories),
        IReadOnlyList<CategorySearchResult> found => ValidCategorySearch(found),
        IReadOnlyList<ProductCategoryChoice> choices => ValidProductCategories(choices),
        IReadOnlyList<ProductOrderUnit> units => ValidProductOrderUnits(units),
        IReadOnlyList<FieldSales.Ordering.Contracts.OrderReleaseListItem> releases => ValidOrderReleases(releases),
        // As in the Directory and Coverage clients, a reply type with no checks is refused rather than shown unchecked.
        _ => false
    };

    private static bool ValidSession(FieldSales.StaffAccess.StaffSessionResponse session) =>
        !string.IsNullOrWhiteSpace(session.Subject) && session.Roles is not null;

    private static bool ValidProductSearch(ProductSearchResponse search) =>
        search.Items is not null && search.Categories is not null && search.Brands is not null
        && search.Items.All(item => item is not null && item.Code is not null && item.Name is not null
            && item.Breadcrumb is not null && item.Breadcrumb.All(part => part is not null && part.Name is not null)
            && item.State is not null && item.Unit is not null && (item.PrimaryBrand is null || item.PrimaryBrand.Name is not null))
        && search.Categories.All(category => category is not null && category.Path is not null)
        && search.Brands.All(brand => brand is not null && brand.Name is not null);

    private static bool ValidProductDetails(ProductDetails details) =>
        details.Product is not null && details.Product.Name is not null
        && details.Breadcrumb is not null && details.PriceHistory is not null && details.Attributes is not null
        && (details.QuantityBreaks is null || details.QuantityBreaks.All(entry => entry is not null))
        && (details.Availability is null || details.Availability.Label is not null);

    private static bool ValidCategoryDetails(CategoryDetails details) =>
        details.Category is not null && details.Category.Name is not null
        && details.Breadcrumb is not null && details.Children is not null && details.Products is not null;

    private static bool ValidPriceTier(PriceTierDetails tier) =>
        tier.Name is not null && tier.Overrides is not null && PriceTierShapes.IsKnown(tier.Shape)
        && tier.Overrides.All(entry => entry is not null && entry.Code is not null && entry.Name is not null && entry.Unit is not null);

    private static bool ValidPriceTiers(IReadOnlyList<PriceTierListItem> tiers) =>
        tiers.All(tier => tier is not null && tier.Name is not null && PriceTierShapes.IsKnown(tier.Shape));

    private static bool ValidCustomerTiers(CustomerTiersDetails held) =>
        held.HeldTierIds is not null && held.Tiers is not null
        && held.Tiers.All(tier => tier is not null && tier.Name is not null && PriceTierShapes.IsKnown(tier.Shape));

    private static bool ValidCustomerPriceSample(CustomerPriceSample sample) =>
        sample.MostOrdered is not null && sample.Found is not null
        && sample.MostOrdered.Concat(sample.Found).All(row => row is not null && row.Code is not null && row.Name is not null && row.Unit is not null);

    private static bool ValidOrderList(FieldSales.Ordering.Contracts.OrderListPage list) =>
        list.Status is not null && list.Orders is not null
        && list.Locations is not null && list.Reps is not null
        && list.Orders.All(order => order is not null && order.Reference is not null && order.Location is not null
            && order.Rep is not null && order.Status is not null)
        && list.Locations.Concat(list.Reps).All(choice => choice is not null && choice.Value is not null && choice.Name is not null);

    private static bool ValidHeldOrders(FieldSales.Ordering.Contracts.HeldOrderList held) =>
        held.Orders is not null
        && held.Orders.All(order => order is not null && order.Reference is not null && order.Location is not null && order.Note is not null);

    private static bool ValidOrderRecord(FieldSales.Ordering.Contracts.OrderRecord order) =>
        order.Reference is not null && order.Location is not null
        && order.CapturedBy is not null && order.Status is not null && order.Notes is not null && order.Lines is not null
        && order.Notes.All(note => note is not null)
        && order.Lines.All(line => line is not null && line.ProductName is not null && line.Unit is not null && line.PriceLabel is not null
            && (line.Sent is null || line.Sent.All(sent => sent is not null)));

    private static bool ValidDespatchForm(FieldSales.Ordering.Contracts.DespatchForm form) =>
        form.Reference is not null && form.Location is not null && form.Status is not null
        && form.Lines is not null && form.Lines.All(line => line is not null && line.ProductName is not null && line.ProductCode is not null
            && line.Unit is not null && line.Sent is not null && line.Sent.All(sent => sent is not null));

    private static bool ValidCategories(IReadOnlyList<CategoryItem> categories) =>
        categories.All(category => category is not null && category.Name is not null);

    private static bool ValidCategorySearch(IReadOnlyList<CategorySearchResult> found) =>
        found.All(result => result is not null && result.Path is not null);

    private static bool ValidProductCategories(IReadOnlyList<ProductCategoryChoice> choices) =>
        choices.All(choice => choice is not null && choice.Path is not null);

    private static bool ValidProductOrderUnits(IReadOnlyList<ProductOrderUnit> units) =>
        units.All(unit => unit is not null && unit.Unit is not null && unit.Orders >= 0);

    private static bool ValidOrderReleases(IReadOnlyList<FieldSales.Ordering.Contracts.OrderReleaseListItem> releases) =>
        releases.All(release => release is not null && release.Status is not null);

    private static async Task<T?> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try { return await response.Content.ReadFromJsonAsync<T>(cancellationToken); }
        catch (JsonException) { return default; }
        catch (NotSupportedException) { return default; }
        catch (HttpRequestException) { return default; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return default; }
    }

    private static async Task<TResult> MapSaveResultAsync<TResult>(
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        TResult? saved,
        TResult unavailable,
        Func<IReadOnlyDictionary<string, string[]>, TResult> invalid,
        TResult? missing = null,
        HttpStatusCode? requiredSuccessStatus = null,
        bool acceptConflictAsInvalid = true)
        where TResult : class
    {
        bool succeeded = requiredSuccessStatus is { } required
            ? response.StatusCode == required
            : response.IsSuccessStatusCode;
        if (saved is not null && succeeded) return saved;
        if (missing is not null && response.StatusCode == HttpStatusCode.NotFound) return missing;
        bool isInvalid = acceptConflictAsInvalid
            ? StaffApiTransport.IsRefusal(response.StatusCode)
            : response.StatusCode == HttpStatusCode.BadRequest;
        if (isInvalid)
            return await ReadErrorsAsync(response, cancellationToken) is { } errors
                ? invalid(errors)
                : unavailable;
        return unavailable;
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
