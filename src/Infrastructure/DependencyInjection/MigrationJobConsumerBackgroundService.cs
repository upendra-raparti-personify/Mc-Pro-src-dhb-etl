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

        // Wait a bit for the application to fully start
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        try
        {
            // Create a scope for scoped services
            using var scope = _serviceProvider.CreateScope();
            var consumer = scope.ServiceProvider.GetRequiredService<IMigrationJobConsumer>();

            _logger.LogInformation("Starting migration job consumer");
            
            await consumer.StartConsumingAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Migration Job Consumer Background Service is stopping");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Migration Job Consumer Background Service encountered an error");
            throw;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Migration Job Consumer Background Service is stopping");
        await base.StopAsync(cancellationToken);
    }
}
