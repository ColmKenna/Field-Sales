using Microsoft.Extensions.Options;

namespace FieldSales.Api.Ordering;

/// <summary>An ordering job that runs once at start-up, to catch up on anything missed while the API was down, and then
/// every minute (T-7.1.1, WI-067 D4.5). It does nothing while its setting is off. Several API instances may run it at once.</summary>
public abstract class PeriodicOrderingJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected abstract bool Enabled { get; }
    /// <summary>The configuration key that switches the job on, for the log.</summary>
    protected abstract string Setting { get; }
    protected abstract Task RunAsync(IServiceProvider services, CancellationToken stoppingToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
        {
            logger.LogInformation("{Job} is off; set {Setting} to run it.", GetType().Name, Setting);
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
            await RunAsync(scope.ServiceProvider, stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The next tick tries again; nothing is lost in between.
            logger.LogError(exception, "{Job} could not run.", GetType().Name);
        }
    }
}

/// <summary>Accepts Pending orders at their cut-off, when <c>OrderAcceptance:Enabled</c> is on.</summary>
public sealed class OrderAcceptanceWorker(IServiceScopeFactory scopes, IOptions<OrderAcceptanceOptions> options, TimeProvider clock,
    ILogger<OrderAcceptanceWorker> logger) : PeriodicOrderingJob(scopes, clock, logger)
{
    protected override bool Enabled => options.Value.Enabled;
    protected override string Setting => $"{OrderAcceptanceOptions.Section}:{nameof(OrderAcceptanceOptions.Enabled)}";

    protected override Task RunAsync(IServiceProvider services, CancellationToken stoppingToken) =>
        services.GetRequiredService<OrderAcceptance>().RunAsync(stoppingToken);
}

/// <summary>Sends due releases to the warehouse, when <c>WarehouseRelease:Enabled</c> is on. While it is off, accepted
/// orders' releases wait, Pending, and nothing is sent.</summary>
public sealed class WarehouseReleaseWorker(IServiceScopeFactory scopes, IOptions<WarehouseReleaseOptions> options, TimeProvider clock,
    ILogger<WarehouseReleaseWorker> logger) : PeriodicOrderingJob(scopes, clock, logger)
{
    protected override bool Enabled => options.Value.Enabled;
    protected override string Setting => $"{WarehouseReleaseOptions.Section}:{nameof(WarehouseReleaseOptions.Enabled)}";

    protected override Task RunAsync(IServiceProvider services, CancellationToken stoppingToken) =>
        services.GetRequiredService<WarehouseReleaseSender>().RunAsync(stoppingToken);
}
