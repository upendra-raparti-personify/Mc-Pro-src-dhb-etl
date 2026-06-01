using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Messaging;

/// <summary>
/// Interface for consuming migration batches from Kafka
/// </summary>
public interface IMessageConsumer
{
    /// <summary>
    /// Start consuming messages from Kafka
    /// </summary>
    Task StartConsumingAsync(Func<migration_batches, Task> messageHandler, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stop consuming messages
    /// </summary>
    Task StopConsumingAsync();
}
