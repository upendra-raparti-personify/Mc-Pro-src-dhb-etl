namespace MCProHistoryMigration.Core.Interfaces.Orchestration;

/// <summary>
/// Orchestrator for consuming and processing migration batches
/// </summary>
public interface IConsumerOrchestrator
{
    /// <summary>
    /// Start consuming and processing migration batches
    /// </summary>
    Task StartProcessingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stop processing
    /// </summary>
    Task StopProcessingAsync();
}
