using System.Net;
using System.Net.Http.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Catalogue.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Api.Tests;

/// <summary>Category, product-record and search behaviour the catalogue endpoints keep through their refactor, and two save errors
/// they now report properly: a duplicate attribute row is a conflict, and every problem with the alternative brands is listed.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Catalogue")]
public sealed class CatalogueEndpointBehaviourTests(ProductApiFixture fixture) : IClassFixture<ProductApiFixture>, IAsyncLifetime
{
    private const string Categories = "/catalogue/categories";
    private readonly ProductPriceApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        await _app.ResetAsync();
        _initialized = true;
    }

    public Task DisposeAsync() => _initialized ? _app.ResetAsync() : Task.CompletedTask;

    [Fact]
    public async Task Should_ListRootsAndChildrenByNameIgnoringCase_When_NamesDifferInCase()
    {
        using HttpClient api = _app.CreateClient();
        Guid parent = await CreateCategoryAsync(api, "parent", null);
        foreach (string name in new[] { "cherry", "Apple", "banana" })
        {
            await CreateCategoryAsync(api, name, null);
            await CreateCategoryAsync(api, name, parent);
        }

        CategoryItem[] roots = (await api.GetFromJsonAsync<CategoryItem[]>(Categories + "/"))!;
        CategoryDetails details = (await api.GetFromJsonAsync<CategoryDetails>($"{Categories}/{parent}"))!;
        ProductCategoryChoice[] choices = (await api.GetFromJsonAsync<ProductCategoryChoice[]>("/catalogue/products/category-choices"))!;

        Assert.Equal(["Apple", "banana", "cherry", "parent"], roots.Select(root => root.Name));
        Assert.Equal(["Apple", "banana", "cherry"], details.Children.Select(child => child.Name));
        Assert.Equal(["Apple", "banana", "cherry", "parent", "parent > Apple", "parent > banana", "parent > cherry"],
            choices.Select(choice => choice.Path));
    }

    [Fact]
    public async Task Should_AllowTheSameNameUnderDifferentParentsAndRefuseItAmongSiblings_When_CategoriesAreCreated()
    {
        using HttpClient api = _app.CreateClient();
        Guid health = await CreateCategoryAsync(api, "Health", null);
        Guid beauty = await CreateCategoryAsync(api, "Beauty", null);
        await CreateCategoryAsync(api, "Lotions", health);
        await CreateCategoryAsync(api, "Lotions", beauty);
        await CreateCategoryAsync(api, "Lotions", null);

        using HttpResponseMessage childTwin = await PostCategoryAsync(api, " lotions ", health);
        using HttpResponseMessage rootTwin = await PostCategoryAsync(api, "HEALTH", null);

        Assert.Equal((HttpStatusCode.Conflict, "A category with this name already exists here."),
            (childTwin.StatusCode, (await childTwin.Content.ReadFromJsonAsync<CatalogueError>())!.Error));
        Assert.Equal(HttpStatusCode.Conflict, rootTwin.StatusCode);
    }

    [Fact]
    public async Task Should_TrimTheNameAndReturnTheNewCategory_When_ACategoryIsCreated()
    {
        using HttpClient api = _app.CreateClient();
        Guid parent = await CreateCategoryAsync(api, "Health", null);

        using HttpResponseMessage created = await PostCategoryAsync(api, "  Suncare  ", parent);

        CategoryItem item = (await created.Content.ReadFromJsonAsync<CategoryItem>())!;
        Assert.Equal((HttpStatusCode.Created, $"/catalogue/categories/{item.Id}"), (created.StatusCode, created.Headers.Location!.OriginalString));
        Assert.Equal((parent, "Suncare"), (item.ParentId!.Value, item.Name));
    }

    [Fact]
    public async Task Should_RefuseWithoutSaving_When_TheParentIsUnknownOrTheNameIsInvalid()
    {
        using HttpClient api = _app.CreateClient();

        using HttpResponseMessage unknownParent = await PostCategoryAsync(api, "Lotions", Guid.NewGuid());
        using HttpResponseMessage blank = await PostCategoryAsync(api, "   ", null);
        using HttpResponseMessage tooLong = await PostCategoryAsync(api, new string('x', 201), null);

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest],
            new[] { unknownParent.StatusCode, blank.StatusCode, tooLong.StatusCode });
        Assert.Equal("Enter a category name of up to 200 characters.", (await blank.Content.ReadFromJsonAsync<CatalogueError>())!.Error);
        Assert.Equal(0, await CountAsync(db => db.Categories));
    }

    [Fact]
    public async Task Should_RenameInPlace_When_OnlyTheCaseOfItsOwnNameChanges()
    {
        using HttpClient api = _app.CreateClient();
        Guid health = await CreateCategoryAsync(api, "Health", null);
        Guid suncare = await CreateCategoryAsync(api, "suncare", health);

        using HttpResponseMessage renamed = await api.PutAsJsonAsync($"{Categories}/{suncare}/name", new { Name = " Suncare " });

        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal(new CategoryItem(suncare, health, "Suncare"), await renamed.Content.ReadFromJsonAsync<CategoryItem>());
    }

    [Fact]
    public async Task Should_RefuseTheRename_When_TheCategoryIsUnknownTheNameIsInvalidOrASiblingHasIt()
    {
        using HttpClient api = _app.CreateClient();
        Guid health = await CreateCategoryAsync(api, "Health", null);
        Guid suncare = await CreateCategoryAsync(api, "Suncare", health);
        await CreateCategoryAsync(api, "Body care", health);
        await CreateCategoryAsync(api, "Root only", null);

        using HttpResponseMessage unknown = await api.PutAsJsonAsync($"{Categories}/{Guid.NewGuid()}/name", new { Name = "Other" });
        using HttpResponseMessage blank = await api.PutAsJsonAsync($"{Categories}/{suncare}/name", new { Name = "" });
        using HttpResponseMessage sibling = await api.PutAsJsonAsync($"{Categories}/{suncare}/name", new { Name = "BODY CARE" });
        using HttpResponseMessage rootName = await api.PutAsJsonAsync($"{Categories}/{suncare}/name", new { Name = "Root only" });

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.OK],
            new[] { unknown.StatusCode, blank.StatusCode, sibling.StatusCode, rootName.StatusCode });
    }

    [Fact]
    public async Task Should_ListBrandsByNameWithTheirRoles_When_AProductHasPrimaryAndArchivedAlternativeBrands()
    {
        Guid product = await _app.SeedAsync(new DateOnly(2026, 8, 1));
        Brand zeta = Brand.Create("Zeta"), alpha = Brand.Create("alpha"), mid = Brand.Create("Mid"), unrelated = Brand.Create("Unused");
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            CatalogueDbContext db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            db.Brands.AddRange(zeta, alpha, mid, unrelated);
            Product saved = await db.Products.Include(item => item.AlternativeBrands).SingleAsync(item => item.Id == product);
            saved.SetBrands(zeta, [alpha, mid, zeta]);
            alpha.Archive();
            await db.SaveChangesAsync();
        }
        using HttpClient api = _app.CreateClient();

        ProductDetails details = (await api.GetFromJsonAsync<ProductDetails>($"/catalogue/products/{product}"))!;

        Assert.Equal(
        [
            new ProductBrandItem(alpha.Id, "alpha", true, false, true),
            new ProductBrandItem(mid.Id, "Mid", false, false, true),
            new ProductBrandItem(zeta.Id, "Zeta", false, true, true)
        ], details.Brands!);
        Assert.Equal(["Mid", "Unused", "Zeta"], details.ClassificationChoices!.Brands.Select(choice => choice.Name));
    }

    [Fact]
    public async Task Should_ReturnNoMatchesButKeepTheChoices_When_TheSearchIsLongerThan400Characters()
    {
        Guid product = await _app.SeedAsync(new DateOnly(2026, 8, 1));
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            CatalogueDbContext db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            db.Brands.Add(Brand.Create("Lotion brand"));
            await db.SaveChangesAsync();
        }
        using HttpClient api = _app.CreateClient();

        ProductSearchResponse found = (await api.GetFromJsonAsync<ProductSearchResponse>("/catalogue/products/search?q=Lotion"))!;
        ProductSearchResponse tooLong = (await api.GetFromJsonAsync<ProductSearchResponse>(
            "/catalogue/products/search?q=" + new string('L', 401)))!;

        Assert.Equal(product, Assert.Single(found.Items).Id);
        Assert.Empty(tooLong.Items);
        Assert.Equal(found.Categories, tooLong.Categories);
        Assert.Equal(found.Brands, tooLong.Brands);
        Assert.NotEmpty(tooLong.Categories);
        Assert.Single(tooLong.Brands);
    }

    [Fact]
    public async Task Should_SayNotFound_When_AnInvalidRequestIsForAProductThatDoesNotExist()
    {
        using HttpClient api = _app.CreateClient();
        string missing = $"/catalogue/products/{Guid.NewGuid()}";

        using HttpResponseMessage unit = await api.PutAsJsonAsync(missing + "/unit", new { Unit = "Furlongs" });
        using HttpResponseMessage breaks = await api.PutAsJsonAsync(missing + "/quantity-breaks", new { Breaks = (object?)null });
        using HttpResponseMessage price = await api.PostAsJsonAsync(missing + "/base-prices", new { BasePrice = (decimal?)null });
        using HttpResponseMessage classification = await api.PutAsJsonAsync(missing + "/classification",
            new { AlternativeBrandIds = new[] { Guid.NewGuid(), Guid.NewGuid() } });
        using HttpResponseMessage attribute = await api.PostAsJsonAsync(missing + "/attributes", new { Value = "x" });

        Assert.All(new[] { unit, breaks, price, classification, attribute },
            response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
    }

    [Fact] // Fix: a duplicate attribute row used to fail the request with a server error.
    public async Task Should_ReportAConflictWithoutSaving_When_AnotherAttributeTakesTheSamePositionFirst()
    {
        Guid product = await _app.SeedAsync(new DateOnly(2026, 8, 1));
        AttributeName size = AttributeName.Create("Size");
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            CatalogueDbContext db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            db.AttributeNames.Add(size);
            await db.SaveChangesAsync();
        }
        _app.BeforeSave.Once((context, cancellationToken) => context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO ProductAttributeValues (Id, ProductId, AttributeNameId, Value, Position) VALUES ({Guid.NewGuid()}, {product}, {size.Id}, {"Earlier"}, {0})",
            cancellationToken));
        using HttpClient api = _app.CreateClient();

        using HttpResponseMessage response = await api.PostAsJsonAsync($"/catalogue/products/{product}/attributes",
            new { NameId = size.Id, Value = "200ml" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("The product or a selected reference changed. Reload the record before continuing.",
            (await response.Content.ReadFromJsonAsync<ProductSaveError>())!.Error);
        Assert.Equal(0, await CountAsync(db => db.ProductAttributeValues));
    }

    [Fact] // Fix: the later brand problem used to replace the earlier one.
    public async Task Should_ListEveryAlternativeBrandProblem_When_OneIsRepeatedAndAnotherNoLongerExists()
    {
        Guid product = await _app.SeedAsync(new DateOnly(2026, 8, 1));
        Brand primary = Brand.Create("SunCo"), alternative = Brand.Create("GlowCo");
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            CatalogueDbContext db = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            db.Brands.AddRange(primary, alternative);
            await db.SaveChangesAsync();
        }
        using HttpClient api = _app.CreateClient();

        using HttpResponseMessage response = await api.PutAsJsonAsync($"/catalogue/products/{product}/classification",
            new { PrimaryBrandId = primary.Id, AlternativeBrandIds = new[] { alternative.Id, alternative.Id, Guid.NewGuid() } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["Choose each alternative brand once.", "The selected brand no longer exists. Choose another."],
            (await response.Content.ReadFromJsonAsync<ProductValidationErrors>())!.Errors["AlternativeBrandIds"]);
    }

    private static Task<HttpResponseMessage> PostCategoryAsync(HttpClient api, string name, Guid? parentId) =>
        api.PostAsJsonAsync(Categories + "/", new { Name = name, ParentId = parentId });

    private static async Task<Guid> CreateCategoryAsync(HttpClient api, string name, Guid? parentId)
    {
        using HttpResponseMessage response = await PostCategoryAsync(api, name, parentId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CategoryItem>())!.Id;
    }

    private async Task<int> CountAsync<T>(Func<CatalogueDbContext, IQueryable<T>> rows)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        return await rows(scope.ServiceProvider.GetRequiredService<CatalogueDbContext>()).CountAsync();
    }
}
