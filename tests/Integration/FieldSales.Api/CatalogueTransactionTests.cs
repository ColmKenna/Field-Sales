using System.Data;
using FieldSales.Api.Catalogue;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Testcontainers.MsSql;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Catalogue")]
public class CatalogueTransactionTests(SqlServerFixture fixture)
{
    [Fact]
    public async Task SqlRetryClearsFailedStateAndUncommittedWorkRollsBack()
    {
        await using var db = new CatalogueDbContext(new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseSqlServer(fixture.CreateConnectionString("Tx"), options => options.EnableRetryOnFailure(2, TimeSpan.Zero, null)).Options);
        await db.Database.MigrateAsync();
        int attempts = 0;
        Guid id = await CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
        {
            Assert.Empty(db.ChangeTracker.Entries());
            var brand = Brand.Create("retried brand");
            db.Brands.Add(brand);
            await db.SaveChangesAsync();
            if (++attempts == 1) throw new TimeoutException("transient timeout after save");
            await transaction.CommitAsync();
            return brand.Id;
        }, default);
        Assert.Equal(2, attempts);
        Assert.Equal(id, (await db.Brands.AsNoTracking().SingleAsync()).Id);
        var failure = new InvalidOperationException("fail after save");
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => CatalogueTransactions.RunAsync(db,
            IsolationLevel.Serializable, async transaction =>
            {
                db.Brands.Add(Brand.Create("rolled back brand"));
                await db.SaveChangesAsync();
                throw failure;
            }, default));
        Assert.Same(failure, actual);
        Assert.Equal(1, await db.Brands.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task CancellationStopsTheWaitBeforeARetry()
    {
        await using var db = new CatalogueDbContext(new DbContextOptionsBuilder<CatalogueDbContext>()
            .UseSqlServer(fixture.CreateConnectionString("TxCancel"), options => options.ExecutionStrategy(
                dependencies => new SlowRetryStrategy(dependencies))).Options);
        await db.Database.EnsureCreatedAsync();
        using CancellationTokenSource cancellation = new();
        int attempts = 0;

        Task run = CatalogueTransactions.RunAsync(db, IsolationLevel.Serializable, async _ =>
        {
            attempts++;
            await cancellation.CancelAsync();
            throw new TimeoutException("transient timeout");
        }, cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, attempts);
    }

    // Retries a timeout after half a minute: long enough that only cancellation can end the wait within the test.
    private sealed class SlowRetryStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 2, maxRetryDelay: TimeSpan.FromMinutes(1))
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TimeoutException;
        protected override TimeSpan? GetNextDelay(Exception lastException) => TimeSpan.FromSeconds(30);
    }
}
