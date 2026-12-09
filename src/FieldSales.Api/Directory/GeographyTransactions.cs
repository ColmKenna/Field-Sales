using System.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Directory;

internal static class GeographyTransactions
{
    // The token reaches the execution strategy too, so cancelling also ends a wait between retries.
    public static Task<T> RunAsync<T>(DirectoryDbContext db, Func<Task<T>> operation, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(operation, async (_, run, token) =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            T result = await run();
            await transaction.CommitAsync(token);
            return result;
        }, verifySucceeded: null, ct);
}

