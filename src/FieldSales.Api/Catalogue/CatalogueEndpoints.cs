using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

public sealed record CreateCategoryRequest(string? Name, Guid? ParentId);
public sealed record RenameCategoryRequest(string? Name);

public static class CatalogueEndpoints
{
    public static void MapCatalogueEndpoints(this WebApplication app)
    {
        RouteGroupBuilder categories = app.MapGroup("/catalogue/categories")
            .RequireAuthorization("HeadOfficeCatalogue");

        categories.MapGet("/", GetRootsAsync);
        categories.MapGet("/search", SearchAsync);
        categories.MapGet("/{id:guid}", GetByIdAsync);
        categories.MapPost("/", CreateAsync);
        categories.MapPut("/{id:guid}/name", RenameAsync);
    }

    private static async Task<IResult> GetRootsAsync(CatalogueDbContext db, CancellationToken cancellationToken)
    {
        List<Category> all = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        var counts = await ReadCountsAsync(db, all, cancellationToken);
        CategoryItem[] roots = all.Where(category => category.ParentId == null)
            .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase).ThenBy(category => category.Id)
            .Select(category => ToCountedItem(category, counts)).ToArray();
        return Results.Ok(roots);
    }

    private static async Task<IResult> SearchAsync(string? q, CatalogueDbContext db, CancellationToken cancellationToken)
    {
        string query = q?.Trim() ?? string.Empty;
        if (query.Length == 0) return Results.Ok(Array.Empty<CategorySearchResult>());
        List<Category> all = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        CategoryTree tree = new(all);
        return Results.Ok(all.Where(category => category.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(category => new CategorySearchResult(category.Id, tree.Path(category.Id)))
            .OrderBy(result => result.Path, StringComparer.OrdinalIgnoreCase).ThenBy(result => result.Id).ToArray());
    }

    private static async Task<IResult> GetByIdAsync(Guid id, CatalogueDbContext db, CancellationToken cancellationToken)
    {
        List<Category> all = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        Category? selected = all.FirstOrDefault(category => category.Id == id);
        if (selected is null) return Results.NotFound();

        CategoryTree tree = new(all);
        var counts = await ReadCountsAsync(db, all, cancellationToken);
        CategoryItem[] children = all.Where(category => category.ParentId == id)
            .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase).ThenBy(category => category.Id)
            .Select(category => ToCountedItem(category, counts)).ToArray();
        ProductItem[] products = await db.Products.AsNoTracking().Where(product => product.CategoryId == id)
            .OrderBy(product => product.Code).ThenBy(product => product.Id)
            .Select(product => new ProductItem(product.Id, product.Code, product.Name, product.CategoryId, product.Unit,
                product.QuantityStep, product.MinimumQuantity))
            .ToArrayAsync(cancellationToken);
        FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment[] breadcrumb = tree.Breadcrumb(id)
            .Select(segment => new FieldSales.Catalogue.Contracts.CategoryBreadcrumbSegment(segment.Id, segment.Name)).ToArray();
        return Results.Ok(new CategoryDetails(ToCountedItem(selected, counts), breadcrumb, children, products));
    }

    private static async Task<IResult> CreateAsync(CreateCategoryRequest request, CatalogueDbContext db,
        CancellationToken cancellationToken)
    {
        if (!NameRules.IsValid(request.Name, Category.MaximumNameLength)) return InvalidName();

        string name = request.Name!.Trim();
        if (request.ParentId is Guid parentId
            && !await db.Categories.AsNoTracking().AnyAsync(category => category.Id == parentId, cancellationToken))
            return Results.NotFound();
        if (await HasSiblingNameAsync(db, request.ParentId, name, null, cancellationToken)) return DuplicateCategory();

        Category added = new(Guid.NewGuid(), request.ParentId, name);
        db.Categories.Add(added);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlServerErrors.IsUniqueViolation(exception))
        {
            return DuplicateCategory();
        }

        return Results.Created($"/catalogue/categories/{added.Id}", ToItem(added));
    }

    private static async Task<IResult> RenameAsync(Guid id, RenameCategoryRequest request, CatalogueDbContext db,
        CancellationToken cancellationToken)
    {
        if (!NameRules.IsValid(request.Name, Category.MaximumNameLength)) return InvalidName();

        Category? category = await db.Categories.SingleOrDefaultAsync(category => category.Id == id, cancellationToken);
        if (category is null) return Results.NotFound();
        string name = request.Name!.Trim();
        if (await HasSiblingNameAsync(db, category.ParentId, name, id, cancellationToken)) return DuplicateCategory();

        category.Rename(name);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlServerErrors.IsUniqueViolation(exception))
        {
            return DuplicateCategory();
        }

        return Results.Ok(ToItem(category));
    }

    // Names use a case-insensitive collation, so these comparisons ignore case. The root and child forms are separate so each
    // can seek its own unique index (UX_Categories_RootName, UX_Categories_SiblingName).
    private static Task<bool> HasSiblingNameAsync(CatalogueDbContext db, Guid? parentId, string name, Guid? exceptId,
        CancellationToken cancellationToken)
    {
        IQueryable<Category> siblings = parentId is Guid parent
            ? db.Categories.AsNoTracking().Where(category => category.ParentId == parent)
            : db.Categories.AsNoTracking().Where(category => category.ParentId == null);
        siblings = siblings.Where(category => category.Name == name);
        if (exceptId is Guid except) siblings = siblings.Where(category => category.Id != except);
        return siblings.AnyAsync(cancellationToken);
    }

    private static IResult InvalidName() =>
        Results.BadRequest(new CatalogueError("Enter a category name of up to 200 characters."));

    private static IResult DuplicateCategory() =>
        Results.Conflict(new CatalogueError("A category with this name already exists here."));

    private static CategoryItem ToItem(Category category) =>
        new(category.Id, category.ParentId, category.Name);

    private static CategoryItem ToCountedItem(Category category,
        IReadOnlyDictionary<Guid, CategoryProductCount> counts) =>
        new(category.Id, category.ParentId, category.Name, counts[category.Id].Here, counts[category.Id].Beneath);

    private static async Task<IReadOnlyDictionary<Guid, CategoryProductCount>> ReadCountsAsync(
        CatalogueDbContext db, IReadOnlyList<Category> categories, CancellationToken cancellationToken)
    {
        Dictionary<Guid, int> directCounts = await db.Products.AsNoTracking()
            .GroupBy(product => product.CategoryId)
            .Select(group => new { CategoryId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.CategoryId, group => group.Count, cancellationToken);
        return CategoryProductCounts.Calculate(categories, directCounts);
    }
}
