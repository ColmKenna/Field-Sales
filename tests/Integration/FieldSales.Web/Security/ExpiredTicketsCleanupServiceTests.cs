using FieldSales.Web.Data;
using FieldSales.Web.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Web.Tests;

/// <summary>Runs on SQL Server, the store the sweep's date comparison targets (SQLite cannot translate it). It shares the
/// Catalogue collection's container for its own database.</summary>
[Trait("Category", "Integration")]
[Collection(CatalogueSqlServerCollection.Name)]
public sealed class ExpiredTicketsCleanupServiceTests(CatalogueSqlServerFixture sql)
{
    [Fact]
    public async Task Should_SweepOnStartAndThenHourly_When_TicketsExpire()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
        // Each call names a new database, so take one for every scope to share.
        string connectionString = sql.CreateConnectionString("Tickets");
        ServiceCollection services = new();
        services.AddDbContext<StaffWebDbContext>(options => options.UseSqlServer(connectionString));
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using (AsyncServiceScope scope = provider.CreateAsyncScope())
        {
            StaffWebDbContext db = scope.ServiceProvider.GetRequiredService<StaffWebDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Tickets.AddRange(
                new StoredTicket { Key = "expired", ProtectedValue = [1], ExpiresUtc = clock.GetUtcNow().AddMinutes(-1) },
                new StoredTicket { Key = "live", ProtectedValue = [1], ExpiresUtc = clock.GetUtcNow().AddMinutes(30) });
            await db.SaveChangesAsync();
        }
        ErrorLog log = new();
        using ExpiredTicketsCleanupService service = new(provider.GetRequiredService<IServiceScopeFactory>(), clock, log);

        await service.StartAsync(CancellationToken.None);
        try
        {
            // A process recycled within the hour must still sweep, so the first sweep runs on start.
            string[] afterStart = await KeysWhenAsync(provider, keys => !keys.Contains("expired"));
            Assert.Empty(log.Errors);
            Assert.Equal(["live"], afterStart);

            clock.Advance(TimeSpan.FromHours(1));
            Assert.Empty(await KeysWhenAsync(provider, keys => keys.Length == 0));
            Assert.Empty(log.Errors);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await using AsyncServiceScope scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<StaffWebDbContext>().Database.EnsureDeletedAsync();
        }
        // Stopping the host ends the loop without logging an error.
        Assert.Empty(log.Errors);
    }

    private sealed class ErrorLog : ILogger<ExpiredTicketsCleanupService>
    {
        public System.Collections.Concurrent.ConcurrentQueue<Exception?> Errors { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) Errors.Enqueue(exception);
        }
    }

    /// <summary>The stored keys once <paramref name="done"/> holds for them, or as they are after five seconds.</summary>
    private static async Task<string[]> KeysWhenAsync(ServiceProvider provider, Func<string[], bool> done)
    {
        // The sweep runs on the service's own task, so the test polls its result, up to five seconds of real time.
        System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            await using AsyncServiceScope scope = provider.CreateAsyncScope();
            string[] keys = await scope.ServiceProvider.GetRequiredService<StaffWebDbContext>().Tickets
                .Select(ticket => ticket.Key).OrderBy(key => key).ToArrayAsync();
            if (done(keys) || waited.Elapsed > TimeSpan.FromSeconds(5)) return keys;
            await Task.Delay(20);
        }
    }
}
