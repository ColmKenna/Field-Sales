using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Catalogue.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.TestHost;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Catalogue")]
public sealed class ProductSearchApiTests(ProductApiFixture fixture) : IClassFixture<ProductApiFixture>, IAsyncLifetime
{
    private readonly ProductPriceApplication app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _initialized = true;
    }

    public Task DisposeAsync() => _initialized ? app.ResetAsync() : Task.CompletedTask;
    [Theory]
    [InlineData("SPF30", 3)]
    [InlineData("  spf30  ", 3)]
    [InlineData("SUN-0342", 1)]
    [InlineData("SunCo", 2)]
    [InlineData("GlowCo", 2)]
    [InlineData("Irish Health Supplies", 1)]
    public async Task Should_FindDistinctProductsWithFullDetails_When_AnySearchFieldMatches(string query, int count)
    {
        var seed = await SeedAsync();
        using var api = app.CreateClient();
        var result = await SearchAsync(api, query);
        Assert.Equal(count, result.Items.Count);
        Assert.Equal(count, result.Items.Select(item => item.Id).Distinct().Count());
        Assert.All(result.Items, item => { Assert.Equal("Active", item.State); Assert.NotEmpty(item.Breadcrumb); });
        if (query.Trim().Equals("SPF30", StringComparison.OrdinalIgnoreCase))
        {
            var first = result.Items.Single(item => item.Id == seed.First);
            var other = result.Items.Single(item => item.Id == seed.Other);
            Assert.Equal(first.Name, other.Name);
            Assert.NotEqual(string.Join(" > ", first.Breadcrumb.Select(s => s.Name)), string.Join(" > ", other.Breadcrumb.Select(s => s.Name)));
            Assert.Equal("SunCo", first.PrimaryBrand!.Name);
            Assert.Equal(12.50m, first.CurrentPrice!.Amount);
        }
    }

    [Fact]
    public async Task Should_ListAll180AndNoNeighbours_When_CategorySubtreeIsSelected()
    {
        var seed = await SeedAsync(bulk: true);
        using var api = app.CreateClient();
        List<ProductSearchItem> all = [];
        for (int page = 1; page <= 4; page++)
        {
            var result = await SearchAsync(api, category: seed.Suncare, page: page);
            Assert.Equal(180, result.TotalCount);
            Assert.Equal(page, result.Page);
            Assert.Equal(50, result.PageSize);
            Assert.Equal(page < 4 ? 50 : 30, result.Items.Count);
            all.AddRange(result.Items);
        }
        Assert.Equal(180, all.Count);
        Assert.Equal(180, all.Select(item => item.Id).Distinct().Count());
        Assert.DoesNotContain(all, item => item.Id == seed.Other);
        Assert.All(all, item => Assert.Contains(item.Breadcrumb, part => part.Id == seed.Suncare));
        Assert.Contains(all, item => item.Breadcrumb.Count >= 7);
        Assert.Contains(all, item => item.Breadcrumb.Last().Id == seed.Suncare);
        Assert.Equal(all.OrderBy(item => item.Code).ThenBy(item => item.Id).Select(item => item.Id), all.Select(item => item.Id));
    }

    [Fact]
    public async Task Should_ClampPageAndPageSizeAndHandleOutOfRangePages_When_PagingParametersAreProvided()
    {
        var seed = await SeedAsync(bulk: true);
        using var api = app.CreateClient();

        var clampedLow = await SearchAsync(api, category: seed.Suncare, page: -3, pageSize: 0);
        Assert.Equal(180, clampedLow.TotalCount);
        Assert.Equal(1, clampedLow.Page);
        Assert.Equal(1, clampedLow.PageSize);
        Assert.Single(clampedLow.Items);

        var clampedHigh = await SearchAsync(api, category: seed.Suncare, page: 1, pageSize: 500);
        Assert.Equal(180, clampedHigh.TotalCount);
        Assert.Equal(1, clampedHigh.Page);
        Assert.Equal(200, clampedHigh.PageSize);
        Assert.Equal(180, clampedHigh.Items.Count);

        var pastEnd = await SearchAsync(api, category: seed.Suncare, page: 10, pageSize: 50);
        Assert.Equal(180, pastEnd.TotalCount);
        Assert.Equal(10, pastEnd.Page);
        Assert.Equal(50, pastEnd.PageSize);
        Assert.Empty(pastEnd.Items);

        var pastEndWithoutChoices = await SearchAsync(api, category: seed.Suncare, page: 10, pageSize: 50, includeChoices: false);
        Assert.Equal(180, pastEndWithoutChoices.TotalCount);
        Assert.Equal(10, pastEndWithoutChoices.Page);
        Assert.Equal(50, pastEndWithoutChoices.PageSize);
        Assert.Empty(pastEndWithoutChoices.Items);
        Assert.Empty(pastEndWithoutChoices.Categories);
        Assert.Empty(pastEndWithoutChoices.Brands);
    }

    [Fact]
    public async Task Should_MatchCodeNameBrandAndSupplierTogether_When_QueryMatchesBothBrandAndSupplier()
    {
        var seed = await SeedAsync();
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            Brand nordicBrand = Brand.Create("Nordic Brand");
            Brand otherBrand = Brand.Create("Plain Brand");
            Supplier nordicSupplier = Supplier.Create("Nordic Supply");
            db.AddRange(nordicBrand, otherBrand, nordicSupplier);

            Product byName = Product.Create("NORD-1", "Nordic Balm", seed.Suncare, 9.00m, new(2026, 8, 1));
            Product byPrimaryBrand = Product.Create("PLAIN-1", "Plain Balm", seed.Suncare, 9.00m, new(2026, 8, 1));
            byPrimaryBrand.SetBrands(nordicBrand, []);
            Product byAlternativeBrand = Product.Create("PLAIN-2", "Plain Cream", seed.Suncare, 9.00m, new(2026, 8, 1));
            byAlternativeBrand.SetBrands(otherBrand, [nordicBrand]);
            Product bySupplier = Product.Create("PLAIN-3", "Plain Gel", seed.Suncare, 9.00m, new(2026, 8, 1));
            bySupplier.SetClassification(null, nordicSupplier);
            db.AddRange(byName, byPrimaryBrand, byAlternativeBrand, bySupplier);
            await db.SaveChangesAsync();
        }

        using var api = app.CreateClient();
        var result = await SearchAsync(api, "Nordic");
        Assert.Equal(4, result.TotalCount);
        Assert.Equal(["NORD-1", "PLAIN-1", "PLAIN-2", "PLAIN-3"], result.Items.Select(item => item.Code));
    }

    [Fact]
    public async Task Should_ReturnChoicesWithZeroMatches_When_OverlongQueryIncludesChoices()
    {
        await SeedAsync();
        using var api = app.CreateClient();

        var tooLongWithChoices = await SearchAsync(api, new string('x', 401), includeChoices: true);
        Assert.Equal(0, tooLongWithChoices.TotalCount);
        Assert.Empty(tooLongWithChoices.Items);
        Assert.NotEmpty(tooLongWithChoices.Categories);
        Assert.NotEmpty(tooLongWithChoices.Brands);
    }

    [Fact]
    public async Task Should_OmitChoicesWhileKeepingBreadcrumbsAndPrimaryBrand_When_IncludeChoicesIsFalse()
    {
        var seed = await SeedAsync();
        using var api = app.CreateClient();

        var result = await SearchAsync(api, "SPF30", page: 1, pageSize: 20, includeChoices: false);
        Assert.Equal(3, result.TotalCount);
        Assert.Equal(1, result.Page);
        Assert.Equal(20, result.PageSize);
        Assert.Equal(3, result.Items.Count);
        Assert.Empty(result.Categories);
        Assert.Empty(result.Brands);

        var first = result.Items.Single(item => item.Id == seed.First);
        Assert.Equal("SunCo", first.PrimaryBrand!.Name);
        Assert.Equal("Health > Skincare > Suncare > Lotions", string.Join(" > ", first.Breadcrumb.Select(s => s.Name)));

        var tooLong = await SearchAsync(api, new string('x', 401), includeChoices: false);
        Assert.Equal(0, tooLong.TotalCount);
        Assert.Empty(tooLong.Items);
        Assert.Empty(tooLong.Categories);
        Assert.Empty(tooLong.Brands);

        using var unknownBrand = await api.GetAsync($"/catalogue/products/search?brandId={Guid.NewGuid()}&includeChoices=false");
        Assert.Equal(HttpStatusCode.NotFound, unknownBrand.StatusCode);
        using var unknownCategory = await api.GetAsync($"/catalogue/products/search?categoryId={Guid.NewGuid()}&includeChoices=false");
        Assert.Equal(HttpStatusCode.NotFound, unknownCategory.StatusCode);
    }

    [Fact]
    public async Task Should_BatchEffectiveBasePricesForPagedProductsOnly_When_MultiplePricesExist()
    {
        var seed = await SeedAsync();
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            var first = await db.Products.Include(p => p.BasePrices).SingleAsync(p => p.Id == seed.First);
            first.AddBasePrice(13.75m, new(2026, 9, 1));
            first.AddBasePrice(99.00m, new(2026, 12, 1));
            await db.ProductBasePrices.Where(p => p.ProductId == seed.Other).ExecuteDeleteAsync();
            db.ProductBasePrices.Add(ProductBasePrice.Create(seed.Other, 50m, new(2026, 12, 1)));
            await db.SaveChangesAsync();
        }
        using var api = app.CreateClient();

        var page1 = await SearchAsync(api, page: 1, pageSize: 2, includeChoices: false);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.Items.Count);
        Assert.Null(page1.Items.Single(i => i.Id == seed.Other).CurrentPrice);
        Assert.Equal(11.20m, page1.Items.Single(i => i.Code == "SUN-0341").CurrentPrice!.Amount);

        var page2 = await SearchAsync(api, page: 2, pageSize: 2, includeChoices: false);
        Assert.Equal(3, page2.TotalCount);
        var only = Assert.Single(page2.Items);
        Assert.Equal(seed.First, only.Id);
        Assert.Equal(13.75m, only.CurrentPrice!.Amount);
    }

    [Fact]
    public async Task Should_IntersectFiltersAndReturnEmptyMatches_When_SearchCategoryAndBrandAreCombined()
    {
        var seed = await SeedAsync();
        using var api = app.CreateClient();
        Assert.Equal(2, (await SearchAsync(api, "SPF30", seed.Suncare, seed.Primary)).Items.Count);
        Assert.Single((await SearchAsync(api, "0342", seed.Suncare, seed.Primary)).Items);
        Assert.Empty((await SearchAsync(api, "Body", seed.Suncare)).Items);
        Assert.Empty((await SearchAsync(api, "missing")).Items);
        Assert.Equal(3, (await SearchAsync(api, "   ")).Items.Count);
        foreach (string literal in new[] { "%", "_", "[SPF]", "' OR 1=1 --", "Health & Care" })
            Assert.Empty((await SearchAsync(api, literal)).Items);
    }

    [Fact]
    public async Task Should_KeepArchivedNamesSearchable_When_BrandOrSupplierIsArchived()
    {
        var seed = await SeedAsync();
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            (await db.Brands.SingleAsync(b => b.Id == seed.Primary)).Archive();
            (await db.Suppliers.SingleAsync()).Archive();
            await db.SaveChangesAsync();
        }
        using var api = app.CreateClient();
        var byBrand = await SearchAsync(api, "SunCo");
        Assert.Equal(2, byBrand.Items.Count);
        Assert.True(byBrand.Items.Single(item => item.Id == seed.First).PrimaryBrand!.IsArchived);
        Assert.True(byBrand.Brands.Single(item => item.Id == seed.Primary).IsArchived);
        Assert.Single((await SearchAsync(api, "Irish Health Supplies")).Items);
    }

    [Theory]
    [InlineData(22, 59, 12.50)]
    [InlineData(23, 0, 13.20)]
    public async Task Should_UseDublinBusinessDateAndExcludeFuturePrices_When_MidnightChanges(int hour, int minute, double amount)
    {
        var seed = await SeedAsync();
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            var product = await db.Products.Include(p => p.BasePrices).SingleAsync(p => p.Id == seed.First);
            product.AddBasePrice(13.20m, new(2026, 10, 1));
            product.AddBasePrice(99m, new(2026, 11, 1));
            await db.SaveChangesAsync();
        }
        await using var host = app.Api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new SearchClock(new(2026, 9, 30, hour, minute, 0, TimeSpan.Zero)));
        }));
        using var api = host.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ProductPriceApplication.Token());
        var result = await SearchAsync(api, "SUN-0342");
        Assert.Equal((decimal)amount, Assert.Single(result.Items).CurrentPrice!.Amount);
    }

    [Fact]
    public async Task Should_ShowNoCurrentPrice_When_FirstPriceIsFutureDated()
    {
        var seed = await SeedAsync();
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            await db.ProductBasePrices.Where(p => p.ProductId == seed.First).ExecuteDeleteAsync();
            db.ProductBasePrices.Add(ProductBasePrice.Create(seed.First, 99m, new(2026, 11, 1)));
            await db.SaveChangesAsync();
        }
        using var api = app.CreateClient();
        Assert.Null(Assert.Single((await SearchAsync(api, "SUN-0342")).Items).CurrentPrice);
    }

    [Fact]
    public async Task Should_RejectInvalidFiltersAndUnauthorisedReads_When_InputOrAccessIsInvalid()
    {
        await SeedAsync();
        using var api = app.CreateClient();
        foreach (string filter in new[] { "categoryId", "brandId" })
        {
            using var unknown = await api.GetAsync($"/catalogue/products/search?{filter}={Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            using var malformed = await api.GetAsync($"/catalogue/products/search?{filter}=invalid");
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        }
        api.DefaultRequestHeaders.Authorization = null;
        using var missing = await api.GetAsync("/catalogue/products/search");
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ProductPriceApplication.Token(expired: true));
        using var expired = await api.GetAsync("/catalogue/products/search");
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ProductPriceApplication.Token());
        app.Roles.Current = [BusinessRoles.SalesManager];
        using var denied = await api.GetAsync("/catalogue/products/search");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private async Task<Seed> SeedAsync(bool bulk = false)
    {
        app.Roles.Current = [BusinessRoles.HeadOfficeUser];
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
        await db.ProductAlternativeBrands.ExecuteDeleteAsync();
        await db.ProductAttributeValues.ExecuteDeleteAsync();
        await db.ProductBasePrices.ExecuteDeleteAsync();
        await db.Products.ExecuteDeleteAsync();
        foreach (var category in (await db.Categories.ToListAsync()).Reverse<Category>()) db.Categories.Remove(category);
        await db.SaveChangesAsync();
        await db.Brands.ExecuteDeleteAsync();
        await db.Suppliers.ExecuteDeleteAsync();
        CategoryTree tree = new([]);
        var health = tree.Add("Health");
        var skincare = tree.Add("Skincare", health.Id);
        var suncare = tree.Add("Suncare", skincare.Id);
        var lotions = tree.Add("Lotions", suncare.Id);
        var body = tree.Add("Body Care", health.Id);
        var bodyLotions = tree.Add("Lotions", body.Id);
        db.Categories.AddRange(health, skincare, suncare, lotions, body, bodyLotions);
        Brand primary = Brand.Create("SunCo"), alternative = Brand.Create("GlowCo");
        Supplier supplier = Supplier.Create("Irish Health Supplies");
        db.AddRange(primary, alternative, supplier);
        Product first = Product.Create("SUN-0342", "SPF30 Sun Lotion 200ml", lotions.Id, 12.50m, new(2026, 8, 1));
        first.SetBrands(primary, [alternative, primary]);
        first.SetClassification(null, supplier);
        Product second = Product.Create("SUN-0341", "SPF30 Sun Lotion v2 200ml", lotions.Id, 11.20m, new(2026, 8, 1));
        second.SetBrands(alternative, [primary]);
        Product other = Product.Create("BODY-0342", first.Name, bodyLotions.Id, 10m, new(2026, 8, 1));
        db.AddRange(first, second, other);
        if (bulk)
        {
            var kids = tree.Add("Kids", suncare.Id);
            var sprays = tree.Add("Sprays", suncare.Id);
            var deep = tree.Add("Travel", sprays.Id);
            var deeper = tree.Add("Mini", deep.Id);
            var leaf = tree.Add("Pocket", deeper.Id);
            db.Categories.AddRange(kids, sprays, deep, deeper, leaf);
            foreach (var pair in new[] { (suncare.Id, 12), (lotions.Id, 62), (kids.Id, 48), (leaf.Id, 56) })
                for (int i = 0; i < pair.Item2; i++)
                    db.Products.Add(Product.Create($"BULK-{pair.Id:N}-{i:D3}", "Sun care", pair.Id, 1m, new(2026, 8, 1)));
        }
        await db.SaveChangesAsync();
        return new(first.Id, other.Id, suncare.Id, primary.Id);
    }

    private static async Task<ProductSearchResponse> SearchAsync(HttpClient api, string query = "", Guid? category = null, Guid? brand = null,
        int? page = null, int? pageSize = null, bool? includeChoices = null)
    {
        string url = "/catalogue/products/search?q=" + Uri.EscapeDataString(query);
        if (category is Guid categoryId) url += "&categoryId=" + categoryId;
        if (brand is Guid brandId) url += "&brandId=" + brandId;
        if (page is int p) url += "&page=" + p;
        if (pageSize is int ps) url += "&pageSize=" + ps;
        if (includeChoices is bool ic) url += "&includeChoices=" + (ic ? "true" : "false");
        return (await api.GetFromJsonAsync<ProductSearchResponse>(url))!;
    }
    private sealed record Seed(Guid First, Guid Other, Guid Suncare, Guid Primary);
    private sealed class SearchClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
