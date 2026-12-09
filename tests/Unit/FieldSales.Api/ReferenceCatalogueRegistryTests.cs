using FieldSales.Api.Catalogue;
using FieldSales.ReferenceData;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class ReferenceCatalogueRegistryTests
{
    [Fact]
    public void Registry_RejectsMissingAndDuplicateSourcesAndResolvesUnknownKeys()
    {
        using var db = new CatalogueDbContext(new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseSqlServer("Server=localhost;Database=unused;Integrated Security=True;TrustServerCertificate=True").Options);
        IReferenceListStore[] stores = [new BrandListStore(db)];
        ReferenceCatalogueRegistry missing = new(stores, []);
        Assert.Null(missing.Find("unknown"));
        Assert.Throws<InvalidOperationException>(missing.ValidateRegistrations);
        ReferenceCatalogueRegistry duplicate = new(stores, [new ProductBrandUsageSource(db), new ProductBrandUsageSource(db)]);
        Assert.Throws<InvalidOperationException>(duplicate.ValidateRegistrations);
        new ReferenceCatalogueRegistry(stores, [new ProductBrandUsageSource(db)]).ValidateRegistrations();
    }

    [Fact]
    public async Task SourceFailure_RemainsUnavailableWithItsOriginalCause()
    {
        using var db = new CatalogueDbContext(new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseSqlServer("Server=localhost;Database=unused;Integrated Security=True;TrustServerCertificate=True").Options);
        InvalidOperationException cause = new("source unavailable");
        var reader = new ReferenceUsageReader(new([new BrandListStore(db)], [new FailedSource(cause)]), NullLogger<ReferenceUsageReader>.Instance);
        var error = await Assert.ThrowsAsync<ReferenceUsageUnavailableException>(() =>
            reader.ReadManyAsync(ReferenceListKeys.Brands, [Guid.NewGuid()], CancellationToken.None));
        Assert.Same(cause, error.InnerException);
    }

    private sealed class FailedSource(Exception cause) : IReferenceUsageSource
    {
        public string SourceKey => "products";
        public bool Supports(string listKey) => listKey == ReferenceListKeys.Brands;
        public Task<ReferenceCount> CountAsync(ReferenceItemKey item, CancellationToken cancellationToken) => throw cause;
    }
}
