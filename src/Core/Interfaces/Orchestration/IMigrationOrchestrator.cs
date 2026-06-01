using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Orchestration;

/// <summary>
/// Main orchestrator for managing migration lifecycle
/// </summary>
public interface IMigrationOrchestrator
{
    /// <summary>
    /// Initiate a new migration job.
    /// Pass bulkRunId and phase when called from BulkMigrationOrchestrator so the job
    /// can be linked back to the owning BulkMigrationRun for phase-completion tracking.
    /// </summary>
    Task<Guid> InitiateMigrationAsync(
        string clientId,
        List<string> entities,
        DateTime startDate,
        DateTime endDate,
        Guid? bulkRunId = null,
        int? phase = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stop an ongoing migration
    /// </summary>
    /// <summary>
    /// Republish an existing migration job to Kafka without creating a new DB record.
    /// Resets status to Pending if the job was previously marked Failed by a publish error.
    /// </summary>
    Task RepublishJobAsync(Guid migrationId, CancellationToken cancellationToken = default);

    Task StopMigrationAsync(Guid migrationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retry failed records for a migration
    /// </summary>
    Task RetryFailedRecordsAsync(Guid migrationId, List<Guid>? failedRecordIds = null, CancellationToken cancellationToken = default );

    /// <summary>
    /// Get migration status and statistics
    /// </summary>
    Task<MigrationStatistics> GetMigrationStatusAsync(Guid migrationId, CancellationToken cancellationToken = default);
}
