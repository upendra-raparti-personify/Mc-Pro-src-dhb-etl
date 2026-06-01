using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Repositories;

/// <summary>
/// Repository for managing migration data persistence
/// </summary>
public interface IMigrationRepository
{
    // Migration Job operations
    Task<Migration_Jobs?> GetMigrationJobAsync(Guid migrationId, CancellationToken cancellationToken = default);
    Task CreateMigrationJobAsync(Migration_Jobs job, CancellationToken cancellationToken = default);
    Task UpdateMigrationJobAsync(Migration_Jobs job, CancellationToken cancellationToken = default);
    Task<List<Migration_Jobs>> GetActiveMigrationsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns InProgress jobs whose UpdatedAt (or CreatedAt if never updated) is older than
    /// <paramref name="stuckThreshold"/>. These are candidates for recovery after a pod crash.
    /// </summary>
    Task<List<Migration_Jobs>> GetStuckInProgressJobsAsync(TimeSpan stuckThreshold, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns Pending bulk-run jobs whose CreatedAt is older than <paramref name="stuckThreshold"/>.
    /// These are jobs whose Kafka message was never consumed (consumer was down at publish time).
    /// </summary>
    Task<List<Migration_Jobs>> GetStuckPendingBulkJobsAsync(TimeSpan stuckThreshold, CancellationToken cancellationToken = default);

    // Migration Batch operations
    Task<migration_batches?> GetBatchAsync(Guid batchId, CancellationToken cancellationToken = default);
    Task CreateBatchAsync(migration_batches batch, CancellationToken cancellationToken = default);
    Task UpdateBatchAsync(migration_batches batch, CancellationToken cancellationToken = default);
    Task<List<migration_batches>> GetBatchesByMigrationAsync(Guid migrationId, CancellationToken cancellationToken = default);
    Task<int> GetBatchCountAsync(Guid migrationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns batches still in Pending or Processing state that were created before the cutoff.
    /// These are candidates for re-publishing after a pod crash that aborted in-flight batch tasks.
    /// </summary>
    Task<List<migration_batches>> GetStuckBatchesAsync(TimeSpan stuckThreshold, CancellationToken cancellationToken = default);

    // Migration Record operations
    Task<MigrationRecord?> GetRecordAsync(Guid recordId, CancellationToken cancellationToken = default);
    Task CreateRecordAsync(MigrationRecord record, CancellationToken cancellationToken = default);
    Task CreateRecordsAsync(List<MigrationRecord> records, CancellationToken cancellationToken = default);
    Task UpdateRecordAsync(MigrationRecord record, CancellationToken cancellationToken = default);
    Task UpdateRecordsAsync(List<MigrationRecord> records, CancellationToken cancellationToken = default);
    Task<List<MigrationRecord>> GetFailedRecordsAsync(Guid? migrationId = null, List<Guid>? failedRecords = null, CancellationToken cancellationToken = default);
    Task<List<MigrationRecord>> GetRecordsByBatchAsync(Guid batchId, CancellationToken cancellationToken = default);

    // Statistics
    Task<MigrationStatistics> GetMigrationStatisticsAsync(Guid migrationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates migration statistics by incrementing success and failure counts
    /// </summary>
    /// <param name="migrationId">The unique identifier of the migration job</param>
    /// <param name="successCount">Number of successfully processed records to add</param>
    /// <param name="failureCount">Number of failed records to add</param>
    /// <param name="totalRecords">Total number of records in the migration (optional)</param>
    /// <param name="cancellationToken">Cancellation token for async operation</param>
    Task UpdateMigrationStatistics(Guid migrationId, int successCount, int failureCount, int totalRecords = 0, CancellationToken cancellationToken = default);

    // Person DataHub ID Mapping operations (cache table)
    /// <summary>
    /// Get cached DataHub ID for a person by external key
    /// </summary>
    Task<int> GetPersonCountByDataHubIDAsync(
        Guid productId,
        Guid dataHubId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Create or update person DataHub ID mapping (cache entry)
    /// </summary>
    Task UpsertPersonMappingAsync(
        PersonDataHubIdMapping mapping,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bulk upsert person DataHub ID mappings
    /// </summary>
    Task UpsertPersonMappingsAsync(
        List<PersonDataHubIdMapping> mappings,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Check if person mapping exists
    /// </summary>
    Task<bool> PersonMappingExistsAsync(
        Guid productId,
        Guid mdpClientId,
        string externalKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get person DataHub ID from mapping table by external key
    /// Returns the cached DataHub ID if found, otherwise null
    /// </summary>
    Task<Guid?> GetPersonDataHubIdAsync(
        Guid productId,
        Guid mdpClientId,
        string externalKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bulk insert duplicate person records with IsDuplicate = true and DataHubId = null
    /// </summary>
    Task InsertDuplicatePersonMappingsAsync(
        List<PersonDataHubIdMapping> duplicateMappings,
        CancellationToken cancellationToken = default);
}
