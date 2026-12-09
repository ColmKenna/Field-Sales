using FieldSales.ReferenceData;

namespace FieldSales.Api.Catalogue;

// The catalogue's reference lists: each is a ReferenceListStore over one table, with its labels and usage sources.
public sealed class BrandListStore(CatalogueDbContext db)
    : ReferenceListStore<Brand>(db, new(ReferenceListKeys.Brands, "Brand", "Brands", ["products"]), Brand.Create);
public sealed class ProductProfileListStore(CatalogueDbContext db)
    : ReferenceListStore<ProductProfile>(db, new(ReferenceListKeys.Profiles, "Product Profile", "Product Profiles", ["products"]), ProductProfile.Create);
public sealed class AttributeNameListStore(CatalogueDbContext db)
    : ReferenceListStore<AttributeName>(db, new(ReferenceListKeys.AttributeNames, "Attribute", "Attribute names", ["products"]), AttributeName.Create);
public sealed class SupplierListStore(CatalogueDbContext db)
    : ReferenceListStore<Supplier>(db, new(ReferenceListKeys.Suppliers, "Supplier", "Suppliers", ["products"]), Supplier.Create);
public sealed class RestrictionGroupListStore(CatalogueDbContext db)
    : ReferenceListStore<RestrictionGroup>(db, ListDefinition, RestrictionGroup.Create)
{
    /// <summary>The Coverage area's permission usage source key, counted by RestrictionPermissionUsageSource.</summary>
    public const string PermissionSource = "restriction-permissions";

    // While archived, a group's permissions grant nothing and its products are hidden from every rep (MI-45).
    // A group someone holds is in use, so it can be archived but not deleted.
    private static readonly ReferenceListDefinition ListDefinition = new(ReferenceListKeys.RestrictionGroups,
        "Restriction Group", "Restriction Groups", ["products", PermissionSource],
    [
        new(ReferenceAction.Archive, PermissionSource,
            "permission will be kept but has no effect while archived", "permissions will be kept but have no effect while archived"),
        new(ReferenceAction.Archive, "products",
            "product will be hidden from every rep while archived", "products will be hidden from every rep while archived"),
        new(ReferenceAction.Unarchive, PermissionSource, "permission will take effect again", "permissions will take effect again")
    ]);
}
