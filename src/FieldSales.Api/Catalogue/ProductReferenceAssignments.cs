using System.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

public enum ProductClassificationSaveStatus { Saved, Missing, Invalid }
public sealed record ProductClassificationSaveResult(ProductClassificationSaveStatus Status,
    IReadOnlyDictionary<string, string[]>? Errors = null);

public enum ProductAttributeSaveStatus { Saved, Missing, Invalid }
public sealed record ProductAttributeSaveResult(ProductAttributeSaveStatus Status,
    IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>Loads references and updates products inside the same serializable transaction as retirement. Like retirement, each save
/// reads the reference tables before the product, so the two take their locks in the same order.</summary>
public sealed class ProductReferenceAssignments(CatalogueDbContext db)
{
    public async Task<ProductAttributeSaveResult> SaveAttributeAsync(Guid productId, AddProductAttributeRequest request,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, List<string>> requestErrors = [];
        if (request.NameId is null) AddError(requestErrors, "NameId", "Choose an attribute name.");
        if (request.Value is null) AddError(requestErrors, "Value", "Supply an attribute value; an empty value is allowed.");
        if (requestErrors.Count != 0)
        {
            // Nothing will be saved, so the name and product are read without a transaction or its locks; a missing product answers first.
            if (!await ProductExistsAsync(productId, cancellationToken)) return new ProductAttributeSaveResult(ProductAttributeSaveStatus.Missing);
            if (request.NameId is Guid requestedName)
                ValidateAttributeName(await db.AttributeNames.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.Id == requestedName, cancellationToken), requestErrors);
            return new ProductAttributeSaveResult(ProductAttributeSaveStatus.Invalid, ToResult(requestErrors));
        }
        Guid nameId = request.NameId!.Value;
        string value = request.Value!;

        return await CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
        {
            // The reference table first, then the product: the order retirement locks them in.
            var name = await db.AttributeNames.SingleOrDefaultAsync(item => item.Id == nameId, cancellationToken);
            var product = await db.Products.Include(product => product.AttributeValues)
                .SingleOrDefaultAsync(product => product.Id == productId, cancellationToken);
            if (product is null) return new ProductAttributeSaveResult(ProductAttributeSaveStatus.Missing);
            Dictionary<string, List<string>> errors = [];
            ValidateAttributeName(name, errors);
            if (errors.Count != 0) return new ProductAttributeSaveResult(ProductAttributeSaveStatus.Invalid, ToResult(errors));

            product.AddAttribute(name!, value);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new ProductAttributeSaveResult(ProductAttributeSaveStatus.Saved);
        }, cancellationToken);
    }

    private static void ValidateAttributeName(AttributeName? name, Dictionary<string, List<string>> errors)
    {
        if (name is null) AddError(errors, "NameId", "The selected attribute name no longer exists. Choose another.");
        else if (name.IsArchived) AddError(errors, "NameId", "This attribute name is archived. Choose an active attribute name.");
    }

    public async Task<ProductClassificationSaveResult> SaveClassificationAsync(Guid productId,
        SetProductClassificationRequest request, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Guid> alternatives = request.AlternativeBrandIds ?? [];
        Dictionary<string, List<string>> requestErrors = ValidateClassificationRequest(request.PrimaryBrandId, alternatives);
        if (requestErrors.Count != 0)
        {
            // Nothing will be saved, so the references are read without a transaction or its locks, to list every problem at once.
            ClassificationSelection rejected = await ReadSelectionAsync(productId, request, alternatives, cancellationToken);
            if (rejected.Product is null) return new ProductClassificationSaveResult(ProductClassificationSaveStatus.Missing);
            ValidateClassificationReferences(rejected, request, alternatives, requestErrors);
            return new ProductClassificationSaveResult(ProductClassificationSaveStatus.Invalid, ToResult(requestErrors));
        }

        return await CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
        {
            ClassificationSelection selection = await ReadSelectionAsync(productId, request, alternatives, cancellationToken);
            if (selection.Product is not { } product) return new ProductClassificationSaveResult(ProductClassificationSaveStatus.Missing);

            Dictionary<string, List<string>> errors = [];
            ValidateClassificationReferences(selection, request, alternatives, errors);
            if (errors.Count != 0) return new ProductClassificationSaveResult(ProductClassificationSaveStatus.Invalid, ToResult(errors));

            // Validate every selection before mutating any part of the aggregate.
            product.SetClassification(selection.Profile, selection.Supplier);
            product.SetBrands(request.PrimaryBrandId is Guid brandId ? selection.Brands[brandId] : null,
                alternatives.Select(id => selection.Brands[id]).ToArray());
            product.SetRestrictionGroup(selection.Group);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new ProductClassificationSaveResult(ProductClassificationSaveStatus.Saved);
        }, cancellationToken);
    }

    private sealed record ClassificationSelection(Product? Product, ProductProfile? Profile, Supplier? Supplier,
        RestrictionGroup? Group, IReadOnlyDictionary<Guid, Brand> Brands);

    // The reference tables first, then the product: the order retirement locks them in.
    private async Task<ClassificationSelection> ReadSelectionAsync(Guid productId, SetProductClassificationRequest request,
        IReadOnlyList<Guid> alternatives, CancellationToken cancellationToken)
    {
        var profile = request.ProfileId is Guid p ? await db.ProductProfiles.SingleOrDefaultAsync(item => item.Id == p, cancellationToken) : null;
        var supplier = request.SupplierId is Guid s ? await db.Suppliers.SingleOrDefaultAsync(item => item.Id == s, cancellationToken) : null;
        var group = request.RestrictionGroupId is Guid g ? await db.RestrictionGroups.SingleOrDefaultAsync(item => item.Id == g, cancellationToken) : null;
        var ids = alternatives.Concat(request.PrimaryBrandId is Guid primary ? [primary] : Array.Empty<Guid>()).Distinct().ToArray();
        var brands = await db.Brands.Where(brand => ids.Contains(brand.Id)).ToDictionaryAsync(brand => brand.Id, cancellationToken);
        var product = await db.Products.Include(product => product.AlternativeBrands)
            .SingleOrDefaultAsync(product => product.Id == productId, cancellationToken);
        return new(product, profile, supplier, group, brands);
    }

    private Task<bool> ProductExistsAsync(Guid productId, CancellationToken cancellationToken) =>
        db.Products.AsNoTracking().AnyAsync(product => product.Id == productId, cancellationToken);

    private static Dictionary<string, List<string>> ValidateClassificationRequest(Guid? primaryBrandId, IReadOnlyList<Guid> alternatives)
    {
        Dictionary<string, List<string>> errors = [];
        if (alternatives.Count > 0 && primaryBrandId is null) AddError(errors, "PrimaryBrandId", "Choose a primary brand first");
        if (alternatives.Distinct().Count() != alternatives.Count) AddError(errors, "AlternativeBrandIds", "Choose each alternative brand once.");
        return errors;
    }

    private static void ValidateClassificationReferences(ClassificationSelection selection, SetProductClassificationRequest request,
        IReadOnlyList<Guid> alternatives, Dictionary<string, List<string>> errors)
    {
        Product product = selection.Product!;
        ValidateReference("ProfileId", "profile", request.ProfileId, product.ProductProfileId, selection.Profile, errors);
        ValidateReference("SupplierId", "supplier", request.SupplierId, product.SupplierId, selection.Supplier, errors);
        ValidateReference("RestrictionGroupId", "restriction group", request.RestrictionGroupId, product.RestrictionGroupId,
            selection.Group, errors);

        var previousBrands = product.AlternativeBrands.Select(link => link.BrandId).ToHashSet();
        if (product.PrimaryBrandId is Guid previousPrimary) previousBrands.Add(previousPrimary);
        if (request.PrimaryBrandId is Guid primaryId)
            ValidateBrand("PrimaryBrandId", primaryId, selection.Brands, previousBrands, errors);
        foreach (Guid alternative in alternatives)
            ValidateBrand("AlternativeBrandIds", alternative, selection.Brands, previousBrands, errors);
    }

    private static void ValidateReference(string field, string label, Guid? requestedId, Guid? currentId,
        NamedReferenceItem? item, Dictionary<string, List<string>> errors)
    {
        if (requestedId is not null && item is null)
            AddError(errors, field, $"The selected {label} no longer exists. Choose another.");
        else if (item is { IsArchived: true } && requestedId != currentId)
            AddError(errors, field, $"This {label} is archived. Choose an active {label}.");
    }

    private static void ValidateBrand(string field, Guid id, IReadOnlyDictionary<Guid, Brand> brands,
        IReadOnlySet<Guid> previous, Dictionary<string, List<string>> errors)
    {
        if (!brands.TryGetValue(id, out var brand))
            AddError(errors, field, "The selected brand no longer exists. Choose another.");
        else if (brand.IsArchived && !previous.Contains(id))
            AddError(errors, field, "This brand is archived. Choose an active brand.");
    }

    // Each field keeps every distinct problem, in the order found.
    private static void AddError(Dictionary<string, List<string>> errors, string field, string message)
    {
        if (!errors.TryGetValue(field, out List<string>? messages)) errors[field] = messages = [];
        if (!messages.Contains(message)) messages.Add(message);
    }

    private static IReadOnlyDictionary<string, string[]> ToResult(Dictionary<string, List<string>> errors) =>
        errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());

    public Task SetClassificationAsync(Guid productId, Guid? profileId, Guid? supplierId,
        CancellationToken cancellationToken = default) => CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
    {
        var product = await db.Products.SingleAsync(product => product.Id == productId, cancellationToken);
        var profile = profileId is Guid p ? await db.ProductProfiles.SingleOrDefaultAsync(item => item.Id == p, cancellationToken) : null;
        var supplier = supplierId is Guid s ? await db.Suppliers.SingleOrDefaultAsync(item => item.Id == s, cancellationToken) : null;
        if (profileId is not null && profile is null || supplierId is not null && supplier is null)
            throw new ArgumentException("A selected reference no longer exists.");
        product.SetClassification(profile, supplier);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task SetRestrictionGroupAsync(Guid productId, Guid? groupId,
        CancellationToken cancellationToken = default) => CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
    {
        var product = await db.Products.SingleAsync(product => product.Id == productId, cancellationToken);
        var group = groupId is Guid g ? await db.RestrictionGroups.SingleOrDefaultAsync(item => item.Id == g, cancellationToken) : null;
        if (groupId is not null && group is null) throw new ArgumentException("A selected reference no longer exists.");
        product.SetRestrictionGroup(group);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);

    public Task AddAttributeAsync(Guid productId, Guid nameId, string value,
        CancellationToken cancellationToken = default) => CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
    {
        var product = await db.Products.Include(product => product.AttributeValues)
            .SingleAsync(product => product.Id == productId, cancellationToken);
        var name = await db.AttributeNames.SingleAsync(item => item.Id == nameId, cancellationToken);
        product.AddAttribute(name, value);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }, cancellationToken);
}
