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

        // Wait a bit for the application to fully start
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var consumerOrchestrator = scope.ServiceProvider.GetRequiredService<IConsumerOrchestrator>();

            _logger.LogInformation("Starting consumer orchestrator");
            await consumerOrchestrator.StartProcessingAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Consumer background service is stopping due to cancellation");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fatal error in consumer background service");
            throw;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Consumer background service is stopping");
        await base.StopAsync(cancellationToken);
    }
}
