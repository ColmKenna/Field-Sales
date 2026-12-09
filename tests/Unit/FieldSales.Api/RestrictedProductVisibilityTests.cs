using FieldSales.Api.Catalogue;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class RestrictedProductVisibilityTests
{
    private static readonly DateOnly Day = new(2026, 10, 1);

    private static Product NewProduct(string code, RestrictionGroup? group = null)
    {
        Product product = Product.Create(code, code, Guid.NewGuid(), 5.00m, Day);
        if (group is not null)
            product.SetRestrictionGroup(group);
        return product;
    }

    [Fact]
    public void Should_ReturnOnlyUnrestrictedProducts_When_RepHasNoPermissions()
    {
        RestrictionGroup pharmacy = RestrictionGroup.Create("Pharmacy-only");
        Product unrestricted = NewProduct("P-OPEN");
        Product restricted = NewProduct("P-PHARM", pharmacy);

        Product[] visible = new[] { unrestricted, restricted }.AsQueryable()
            .VisibleToRep(new[] { pharmacy }.AsQueryable(), [])
            .ToArray();

        Assert.Equal([unrestricted.Id], visible.Select(p => p.Id));
    }

    [Fact]
    public void Should_ReturnUnrestrictedAndPermittedActiveGroupProducts_When_RepHoldsPermissions()
    {
        RestrictionGroup allowed = RestrictionGroup.Create("Pharmacy-only");
        RestrictionGroup other = RestrictionGroup.Create("Hospital-only");
        Product unrestricted = NewProduct("P-OPEN");
        Product permitted = NewProduct("P-ALLOWED", allowed);
        Product unpermitted = NewProduct("P-OTHER", other);

        Product[] visible = new[] { unrestricted, permitted, unpermitted }.AsQueryable()
            .VisibleToRep(new[] { allowed, other }.AsQueryable(), [allowed.Id])
            .ToArray();

        Assert.Equal([unrestricted.Id, permitted.Id], visible.Select(p => p.Id));
    }

    [Fact]
    public void Should_HideProductsInArchivedOrMissingRestrictionGroup_When_RepHoldsPermission()
    {
        RestrictionGroup archivedGroup = RestrictionGroup.Create("Archived");
        RestrictionGroup missingGroup = RestrictionGroup.Create("Missing");
        Product archivedProduct = NewProduct("P-ARCH", archivedGroup);
        Product missingProduct = NewProduct("P-MISS", missingGroup);
        archivedGroup.Archive();

        Product[] visible = new[] { archivedProduct, missingProduct }.AsQueryable()
            .VisibleToRep(new[] { archivedGroup }.AsQueryable(), [archivedGroup.Id, missingGroup.Id])
            .ToArray();

        Assert.Empty(visible);
    }

    [Fact]
    public void Should_ThrowArgumentNullException_When_PermittedGroupIdsIsNull()
    {
        IQueryable<Product> products = Array.Empty<Product>().AsQueryable();
        IQueryable<RestrictionGroup> groups = Array.Empty<RestrictionGroup>().AsQueryable();

        Assert.Throws<ArgumentNullException>(() => products.VisibleToRep(groups, null!));
    }
}
