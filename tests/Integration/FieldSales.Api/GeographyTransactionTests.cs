using FieldSales.Api.Directory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Directory")]
public class GeographyTransactionTests(SqlServerFixture fixture)
{
    [Fact]
    public async Task CancellationStopsTheWaitBeforeARetry()
    {
        await using var db = new DirectoryDbContext(new DbContextOptionsBuilder<DirectoryDbContext>()
            .UseSqlServer(fixture.CreateConnectionString("GeoTxCancel"), options => options.ExecutionStrategy(
                dependencies => new SlowRetryStrategy(dependencies))).Options);
        await db.Database.EnsureCreatedAsync();
        using CancellationTokenSource cancellation = new();
        int attempts = 0;

        Task<int> run = GeographyTransactions.RunAsync<int>(db, async () =>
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
