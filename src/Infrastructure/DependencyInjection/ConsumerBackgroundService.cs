using MCProHistoryMigration.Core.Interfaces.Orchestration;

namespace MCProHistoryMigration.Infrastructure.DependencyInjection;

/// <summary>
/// Background service that runs the consumer orchestrator
/// </summary>
public class ConsumerBackgroundService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<ConsumerBackgroundService> _logger;

    public ConsumerBackgroundService(
        IServiceProvider serviceProvider,
        ILogger<ConsumerBackgroundService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Consumer background service starting");

        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        // Restart loop: if the consumer poll loop exits for any reason other than
        // graceful shutdown (e.g. fatal broker error, unhandled exception), restart it
        // after a brief backoff rather than leaving the pod alive but idle.
        // Without this, KEDA sees zero lag (no consumer = no lag measurement) and
        // never scales — a silent processing dead-zone.
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var consumerOrchestrator = scope.ServiceProvider.GetRequiredService<IConsumerOrchestrator>();

                attempt++;
                _logger.LogInformation("Starting consumer orchestrator (attempt {Attempt})", attempt);
                await consumerOrchestrator.StartProcessingAsync(stoppingToken);

                // If StartProcessingAsync returns without cancellation, the loop exited
                // unexpectedly — log and restart after a short delay.
                if (!stoppingToken.IsCancellationRequested)
                    _logger.LogWarning("Consumer orchestrator exited unexpectedly; restarting in 5s...");
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Consumer background service is stopping due to cancellation");
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Consumer background service encountered an error; restarting in 5s...");
            }

            if (!stoppingToken.IsCancellationRequested)
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Consumer background service is stopping");
        await base.StopAsync(cancellationToken);
    }
}
