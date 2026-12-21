namespace GameInventoryApi.Services;

/// <summary>
/// Background scheduler ticking every 10 seconds to drive scheduled maintenance transitions:
/// SCHEDULED -> DRAINING at ScheduledStartUtc, and DRAINING -> MAINTENANCE_ACTIVE once activeMatches == 0 or MaxDrainMinutes expires.
/// </summary>
public sealed class MaintenanceSchedulerService : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(10);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MaintenanceSchedulerService> _logger;

    public MaintenanceSchedulerService(
        IServiceScopeFactory scopeFactory,
        ILogger<MaintenanceSchedulerService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var workflow = scope.ServiceProvider.GetRequiredService<IMaintenanceWorkflowService>();
                await workflow.ProcessScheduledTransitionsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "MaintenanceSchedulerService tick failed.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
