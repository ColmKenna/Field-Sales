using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FieldSales.Api.Catalogue;

public static class CatalogueTransactions
{
    // The token also reaches the execution strategy, so cancelling stops a wait between retries.
    public static Task<T> RunAsync<T>(CatalogueDbContext db, IsolationLevel isolationLevel,
        Func<IDbContextTransaction, Task<T>> operation, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(operation, async (_, run, token) =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(isolationLevel, token);
            return await run(transaction);
        }, verifySucceeded: null, cancellationToken);

    public static Task<T> RunAsync<T>(CatalogueDbContext db, IsolationLevel isolationLevel,
        Func<Task<T>> operation, CancellationToken cancellationToken) =>
        RunAsync(db, isolationLevel, async transaction =>
        {
            T result = await operation();
            await transaction.CommitAsync(cancellationToken);
            return result;
        }, cancellationToken);

    public static Task RunAsync(CatalogueDbContext db, IsolationLevel isolationLevel,
        Func<IDbContextTransaction, Task> operation, CancellationToken cancellationToken) =>
        RunAsync(db, isolationLevel, async transaction => { await operation(transaction); return true; }, cancellationToken);
}
