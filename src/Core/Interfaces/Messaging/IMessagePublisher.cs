using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Messaging;

/// <summary>
/// Interface for publishing migration batches to Kafka
/// </summary>
public interface IMessagePublisher
{
    /// <summary>
    /// Publish a migration batch to Kafka topic
    /// </summary>
    Task PublishBatchAsync(migration_batches batch, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publish multiple batches
    /// </summary>
    Task PublishBatchesAsync(IEnumerable<migration_batches> batches, CancellationToken cancellationToken = default);
}
