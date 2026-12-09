using System.Data;
using System.Text.Json.Serialization;
using FieldSales.ReferenceData;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Catalogue;

public sealed record ReferenceStoredItem(Guid Id, string Name, bool IsArchived,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null);
public interface IReferenceListStore
{
    ReferenceListDefinition Definition { get; }
    /// <param name="includeArchived">False to read only the active items, filtered in the database.</param>
    Task<IReadOnlyList<ReferenceStoredItem>> ListAsync(CancellationToken cancellationToken, bool includeArchived = true);
    Task<ReferenceStoredItem?> FindAsync(Guid id, CancellationToken cancellationToken);
    Task<ReferenceStoredItem?> SaveAsync(Guid? id, string name, CancellationToken cancellationToken);
    Task<ReferenceMutationStatus> RetireAsync(Guid id, ReferenceAction action,
        IReferenceUsageReader usage, CancellationToken cancellationToken);
}
public enum ReferenceMutationStatus { Saved, Missing, Conflict }

public class ReferenceListStore<T>(CatalogueDbContext db, ReferenceListDefinition definition,
    Func<string, T> create) : IReferenceListStore where T : NamedReferenceItem
{
    public ReferenceListDefinition Definition { get; } = definition;
    public async Task<IReadOnlyList<ReferenceStoredItem>> ListAsync(CancellationToken cancellationToken, bool includeArchived = true)
    {
        IQueryable<T> items = db.Set<T>().AsNoTracking();
        if (!includeArchived) items = items.Where(item => !item.IsArchived);
        return await items.OrderBy(item => item.Name)
            .Select(item => new ReferenceStoredItem(item.Id, item.Name, item.IsArchived)).ToArrayAsync(cancellationToken);
    }
    public async Task<ReferenceStoredItem?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Set<T>().AsNoTracking().Where(item => item.Id == id)
            .Select(item => new ReferenceStoredItem(item.Id, item.Name, item.IsArchived)).SingleOrDefaultAsync(cancellationToken);
    public async Task<ReferenceStoredItem?> SaveAsync(Guid? id, string name, CancellationToken cancellationToken)
    {
        T? item = id is null ? create(name) : await db.Set<T>().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (item is null) return null;
        if (id is null) db.Set<T>().Add(item);
        else item.Rename(name);
        await db.SaveChangesAsync(cancellationToken);
        return new(item.Id, item.Name, item.IsArchived);
    }
    public Task<ReferenceMutationStatus> RetireAsync(Guid id, ReferenceAction action,
        IReferenceUsageReader usage, CancellationToken cancellationToken) =>
        CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
        {
            T? item = await db.Set<T>().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (item is null) return ReferenceMutationStatus.Missing;
            var currentUsage = await usage.ReadAsync(new(Definition.Key, id), cancellationToken);
            if (ReferenceRetirementPolicy.Decide(item.IsArchived, currentUsage) != action)
                return ReferenceMutationStatus.Conflict;
            switch (action)
            {
                case ReferenceAction.Delete: db.Set<T>().Remove(item); break;
                case ReferenceAction.Archive: item.Archive(); break;
                case ReferenceAction.Unarchive: item.Unarchive(); break;
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ReferenceMutationStatus.Saved;
        }, cancellationToken);
}
