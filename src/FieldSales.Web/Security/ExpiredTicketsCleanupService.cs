using FieldSales.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Web.Security;

/// <summary>Removes expired sessions nobody came back to (a returning one is removed when it is read). It sweeps on start,
/// then hourly: a process recycled within the hour, such as on an idle timeout, would otherwise never sweep.</summary>
public sealed partial class ExpiredTicketsCleanupService(
    IServiceScopeFactory scopes,
    TimeProvider timeProvider,
    ILogger<ExpiredTicketsCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromHours(1), timeProvider);
        do
        {
            await SweepAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SweepAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<StaffWebDbContext>().Tickets
                .Where(ticket => ticket.ExpiresUtc <= timeProvider.GetUtcNow())
                .ExecuteDeleteAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogExpiredTicketsCleanupFailed(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Expired staff tickets could not be removed.")]
    private static partial void LogExpiredTicketsCleanupFailed(ILogger logger, Exception exception);
}
