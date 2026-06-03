using MCProHistoryMigration.Extraction.Consumer;

namespace MCProHistoryMigration.Infrastructure.DependencyInjection;

/// <summary>
/// Background service that runs the migration job consumer
/// </summary>
public class MigrationJobConsumerBackgroundService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<MigrationJobConsumerBackgroundService> _logger;

    public MigrationJobConsumerBackgroundService(
        IServiceProvider serviceProvider,
        ILogger<MigrationJobConsumerBackgroundService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Migration Job Consumer Background Service starting");

        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        // Restart loop — same rationale as ConsumerBackgroundService: a fatal broker
        // error causes MigrationJobConsumer to break out of its poll loop. Without a
        // restart here the pod stays alive but accepts no new migration jobs.
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var consumer = scope.ServiceProvider.GetRequiredService<IMigrationJobConsumer>();

                attempt++;
                _logger.LogInformation("Starting migration job consumer (attempt {Attempt})", attempt);
                await consumer.StartConsumingAsync(stoppingToken);

                if (!stoppingToken.IsCancellationRequested)
                    _logger.LogWarning("Migration job consumer exited unexpectedly; restarting in 5s...");
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Migration Job Consumer Background Service is stopping");
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Migration Job Consumer Background Service encountered an error; restarting in 5s...");
            }

            if (!stoppingToken.IsCancellationRequested)
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Migration Job Consumer Background Service is stopping");
        await base.StopAsync(cancellationToken);
    }
}
