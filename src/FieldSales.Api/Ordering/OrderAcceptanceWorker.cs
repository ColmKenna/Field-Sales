using Microsoft.Extensions.Options;

namespace FieldSales.Api.Ordering;

/// <summary>Runs order acceptance once at start-up, to catch up on any cut-off missed while the API was down, and then
/// every minute, so an order is accepted within a minute of its cut-off (T-7.1.1, WI-067 D4.5).</summary>
/// <remarks>Does nothing unless <c>OrderAcceptance:Enabled</c> is on. Several API instances may run it at once.</remarks>
public sealed class OrderAcceptanceWorker(IServiceScopeFactory scopes, IOptions<OrderAcceptanceOptions> options, TimeProvider clock,
    ILogger<OrderAcceptanceWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Automatic order acceptance is off; set {Setting} to accept orders at the cut-off.",
                $"{OrderAcceptanceOptions.Section}:{nameof(OrderAcceptanceOptions.Enabled)}");
            return;
        }
        using PeriodicTimer timer = new(Interval, clock);
        do await RunOnceAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<OrderAcceptance>().RunAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The next tick tries again; orders stay Pending until then.
            logger.LogError(exception, "Order acceptance could not run.");
        }
    }
}
