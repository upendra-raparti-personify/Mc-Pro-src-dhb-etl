using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Extraction;

/// <summary>
/// Service responsible for orchestrating the extraction process
/// </summary>
public interface IExtractionService
{
    /// <summary>
    /// Extract entities and create migration batches
    /// </summary>
    Task ExtractAndBatchAsync(Guid migrationId, string clientId, string entityType, DateTime startDate, DateTime endDate, int batchSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extract entities partitioned by month and push batches in parallel with bounded concurrency
    /// </summary>
    Task ExtractAndBatchParallelByMonthAsync(Guid migrationId, string clientId, string entityType, DateTime startDate, DateTime endDate, int batchSize, int maxDegreeOfParallelism = 4, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reassign failed records to a new batch for retry
    /// </summary>
    /// <param name="failedRecords">List of migration records that failed</param>
    /// <param name="originalBatch">The original batch that contained the failed records</param>
    /// <param name="repository">The migration repository to use for reassignment</param>
    /// <returns>A task representing the asynchronous operation</returns>
    Task ReassignFailedRecordsToNewBatchAsync(List<MigrationRecord> failedRecords, IMigrationRepository repository, migration_batches? originalBatch = null, int batchNumber = 0, CancellationToken cancellationToken = default);

}
